// Renders every screen of the client with sample data into PNG files, without a window, in English
// or in another language of the client:
//   dotnet run --project tools/Lobby.Client.Screenshots -- <output folder> [en|ru]

using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Lobby.Client;
using Lobby.Client.Services;
using Lobby.Client.ViewModels;
using Lobby.Client.Views;
using Lobby.Contracts;

string output = args.Length > 0 ? args[0] : "screens";
Directory.CreateDirectory(output);
Loc.Instance.SetLanguage(Loc.FromCode(args.Length > 1 ? args[1] : "en"));

AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();

var settings = new AppSettings { Login = "Viper" };
var api = new SampleApi();
var shell = new ShellViewModel(api, new GameLauncher(settings), settings);
var me = new UserProfile(Guid.NewGuid(), "Viper", 1480, 12, 7);
Guid kodiak = Guid.NewGuid();

SlotInfo Player(int index, Guid id, string login, Army army, int color, int team, int start, bool ready, bool host) =>
    new(index, SlotState.Player, id, login, army, color, team, start, ready, host);
SlotInfo Empty(int index, SlotState state) => new(index, state, null, null, Army.Random, -1, -1, -1, false, false);

var tundra = new RoomInfo(Guid.NewGuid(), "No rush, 2v2", "tournament-tundra", "Tournament Tundra", "local", "Kodiak", 4, 4, false, false,
    new RoomSettings(10000, false), new[]
    {
        Player(0, kodiak, "Kodiak", Army.Usa, 2, 0, 0, true, true),
        Player(1, me.Id, "Viper", Army.UsaAirForce, 4, 0, 1, false, false),
        Player(2, Guid.NewGuid(), "Mirage", Army.China, 1, 1, 2, true, false),
        Player(3, Guid.NewGuid(), "Bastion", Army.Gla, 3, 1, 3, false, false),
        Empty(4, SlotState.Closed), Empty(5, SlotState.Closed), Empty(6, SlotState.Closed), Empty(7, SlotState.Closed),
    });
var desert = new RoomInfo(Guid.NewGuid(), "Quick one in the desert", "tournament-desert", "Tournament Desert", "local", "Ronin", 1, 2, false, false,
    new RoomSettings(10000, false), new[] { Player(0, Guid.NewGuid(), "Ronin", Army.Gla, 0, -1, -1, false, true), Empty(1, SlotState.Open),
        Empty(2, SlotState.Closed), Empty(3, SlotState.Closed), Empty(4, SlotState.Closed), Empty(5, SlotState.Closed), Empty(6, SlotState.Closed), Empty(7, SlotState.Closed) });
var clan = desert with { Id = Guid.NewGuid(), Name = "Clan practice", Host = "Hawkeye", MapName = "Defcon6", Players = 2, MaxPlayers = 6, HasPassword = true };
var ffa = desert with { Id = Guid.NewGuid(), Name = "FFA, everyone for themselves", Host = "Mamba", MapName = "Twilight Flame", Players = 5, MaxPlayers = 8 };

void Chat(Action<ChatMessage> add, params (string From, string Text)[] lines)
{
    DateTimeOffset at = new(2026, 11, 1, 20, 40, 0, TimeSpan.Zero);
    foreach ((string from, string text) in lines)
        add(new ChatMessage(ChatChannels.Global, from, text, at = at.AddMinutes(1)));
}

// A screen size draws the page as the game window of that size shows it: the layout of 1600 x 900
// scaled as GameFrontend scales it, fractions included.
void Capture(string name, ViewModelBase page, bool topBar, bool homeActive = true, Action<MainWindow>? before = null, PixelSize? screen = null)
{
    shell.Me = me;
    shell.OnlineCount = 312;
    shell.Page = page;
    shell.ShowTopBar = topBar;
    shell.HomeActive = homeActive;
    var window = new MainWindow { DataContext = shell, Width = 1600, Height = 900 };
    if (screen is PixelSize size)
    {
        double scale = Math.Min(size.Width / GameFrontend.DesignWidth, size.Height / GameFrontend.DesignHeight);
        window.Width = size.Width / scale;
        window.Height = size.Height / scale;
        window.SetRenderScaling(scale);
    }
    window.Show();
    Dispatcher.UIThread.RunJobs();
    if (before is not null)
    {
        before(window);
        Dispatcher.UIThread.RunJobs();
    }
    window.CaptureRenderedFrame()?.Save(Path.Combine(output, name + ".png"));
    window.Close();
    Console.WriteLine(name);
}

// The pointer over the first control of a kind that matches, as the theme sees it: :pointerover.
Action<MainWindow> Hover<T>(Func<T, bool> which) where T : Avalonia.Controls.Control => window =>
    ((Avalonia.Controls.IPseudoClasses)window.GetVisualDescendants().OfType<T>().First(which).Classes).Add(":pointerover");

// 1. Login
LoginViewModel login = shell.LoginPage;
login.Login = "Viper";
login.Password = "password";
login.ServerOnline = true;
login.ServerChecked = true;
login.GameFound = true;
login.GameChecked = true;
login.GameDirectory = "~/.steam/steam/steamapps/common/Command and Conquer Generals Zero Hour";
login.BestRegion = new RegionChoice(new RegionInfo("eu", "Europe", "127.0.0.1", 8087), 38);
Capture("1-login", login, topBar: false);

// 2. Home
shell.Home.SetOnline(new[] { "Bastion", "Hawkeye", "Kodiak", "Mamba", "Mirage", "Ronin", "Viper" });
shell.Home.SetCounts(4, 2);
Chat(shell.Home.AddChat, ("Kodiak", "anyone for tundra 2v2?"), ("Mirage", "me, but no superweapons"), ("Ronin", "gg, the laser shows now"),
    ("Bastion", "the server holds 60 frames, nice"), ("Viper", "join “No rush”"));
Capture("2-home", shell.Home, topBar: true);
// The pointer over the tab of the page that shows: it keeps its line.
Capture("2b-home-tab-hover", shell.Home, topBar: true,
    before: Hover<Avalonia.Controls.Button>(b => b.Classes.Contains("nav") && b.Classes.Contains("active")));

// 3. Games
shell.Games.SetRooms(new[] { tundra, desert, clan, ffa }, shell.Home);
shell.Games.SetMatches(new[]
{
    new MatchInfo(Guid.NewGuid(), "Rematch", "Tournament Desert", "local", MatchState.Running, new[] { "Echo", "Nomad" }, 1, DateTimeOffset.Now),
    new MatchInfo(Guid.NewGuid(), "Evening 3v3", "Defcon6", "local", MatchState.Paused, new[] { "Tusk", "Falcon", "Pilot", "Bastion" }, 0, DateTimeOffset.Now),
}, shell.Home);
shell.Games.Selected = shell.Games.Rooms[0];
Capture("3-games", shell.Games, topBar: true, homeActive: false);
// No game server has room: the banner under the top bar.
shell.ServersFull = true;
Capture("3c-games-servers-full", shell.Games, topBar: true, homeActive: false);
shell.ServersFull = false;

// 3b. A new room
shell.Games.Maps.Add(new MapChoice(new MapInfo("tournament-desert", "Tournament Desert", 2)));
shell.Games.NewMap = shell.Games.Maps[0];
shell.Games.NewName = "Viper's game";
shell.Games.IsCreating = true;
Capture("3b-new-room", shell.Games, topBar: true, homeActive: false);
shell.Games.IsCreating = false;

// 4. Room
var room = new RoomViewModel(shell, tundra);
room.AddChat(new ChatMessage("room", "Kodiak", "starting in a minute, press ready", DateTimeOffset.Now));
room.AddChat(new ChatMessage("room", "Bastion", "I take GLA, who is with me?", DateTimeOffset.Now));
Capture("4-room", room, topBar: false);

// 4b. The host fills the room with bots
var withBots = desert with
{
    Id = Guid.NewGuid(), Name = "Practice with bots", Host = "Viper", MapName = "Tournament Tundra", Players = 3, MaxPlayers = 4,
    Slots = new[]
    {
        Player(0, me.Id, "Viper", Army.Usa, 2, 0, 0, false, true),
        new SlotInfo(1, SlotState.Bot, null, null, Army.China, 1, 1, -1, true, false, BotDifficulty.Hard),
        new SlotInfo(2, SlotState.Bot, null, null, Army.Gla, 3, 1, -1, true, false, BotDifficulty.Easy),
        Empty(3, SlotState.Open), Empty(4, SlotState.Closed), Empty(5, SlotState.Closed), Empty(6, SlotState.Closed), Empty(7, SlotState.Closed),
    },
};
Capture("4b-room-bots", new RoomViewModel(shell, withBots), topBar: false);

// 4c. A guest still downloads the custom map, which the host sees; the host changes the settings here
var downloading = withBots with
{
    Id = Guid.NewGuid(), Name = "AOD with friends", MapName = "AOD - Massacre Final!",
    Slots = new[]
    {
        Player(0, me.Id, "Viper", Army.Usa, 2, 0, 0, false, true),
        new SlotInfo(1, SlotState.Player, Guid.NewGuid(), "Mirage", Army.China, 1, 0, -1, true, false, BotDifficulty.Hard, 45),
        new SlotInfo(2, SlotState.Bot, null, null, Army.Gla, 3, 1, -1, true, false, BotDifficulty.Easy),
        Empty(3, SlotState.Open), Empty(4, SlotState.Closed), Empty(5, SlotState.Closed), Empty(6, SlotState.Closed), Empty(7, SlotState.Closed),
    },
};
Capture("4c-room-map-download", new RoomViewModel(shell, downloading), topBar: false);

// 4d. The player downloads the map himself: the card in the middle
var ownDownload = new RoomViewModel(shell, tundra) { IsDownloadingMap = true, DownloadingMapName = "AOD - Massacre Final! By Twinsen", MapDownloadPercent = 62 };
Capture("4d-room-own-download", ownDownload, topBar: false);

// 0. Signing in by itself with the saved session
Capture("0-starting", new StartingViewModel(), topBar: false);

// 5. Loading
var ticket = new GameTicket(Guid.NewGuid(), "127.0.0.1", 8100, "C050B02827731604", 1,
    "US=0;M=00maps/tournament tundra;MC=0;MS=114428;SD=1;C=100;SR=0;SC=10000;O=N;S=HKodiak,0,8088,TT,2,2,0,0,1:HViper,0,8088,TT,4,7,1,0,1:" +
    "HMirage,0,8088,TT,1,3,2,1,1:HBastion,0,8088,TT,3,4,3,1,1:X:X:X:X:;", false);
// 2c. The game closed during a match, which waits for the player: the strip to go back to it
shell.ApplyActiveGame(ticket, 154);
Capture("2c-home-rejoin", shell.Home, topBar: true);
shell.ConfirmingAbandon = true;
Capture("2d-home-abandon", shell.Home, topBar: true);
shell.ConfirmingAbandon = false;
shell.ApplyActiveGame(null, 0);

var loading = new LoadingViewModel(shell, ticket, tundra);
loading.GameStarted();
Capture("5-loading", loading, topBar: false);

// 5b. A battle of two sides loads: 32 players, and the game says how far it is
var battleSlots = string.Join(":", new[] { "HViper,0,8088,TT,0,6,0,0,1" }
    .Concat(Enumerable.Range(1, 31).Select(i => $"CH,{i},{2 + i % 12},{(i < 16 ? i : i + 0)},{(i < 16 ? 0 : 1)}")));
var battleTicket = new GameTicket(Guid.NewGuid(), "127.0.0.1", 8100, "C050B02827731604", 0,
    "US=0;M=00maps/destruction station 32;MC=0;MS=1;SD=1;C=100;SR=0;SC=10000;O=N;S=" + battleSlots + ":;", false);
var battle = new LoadingViewModel(shell, battleTicket, null);
battle.GameStarted();
battle.ShowLoad(47);
Capture("5b-loading-battle", battle, topBar: false);
// The load is over and the match begins under this screen: the bar stays full.
battle.ShowLoad(100);
Capture("5c-loading-loaded", battle, topBar: false);

// 5d. The game crashed under the page of the match, and the report of it went to the lobby
var crashedMatch = new LoadingViewModel(shell, ticket, tundra);
crashedMatch.GameStarted();
crashedMatch.GameClosed(crashed: true);
crashedMatch.Report.Status = Loc.F("Report.Sent", "20261102-184858-Viper-8ceb067b");
Capture("5d-loading-crashed", crashedMatch, topBar: false);

// 6. Results
var result = new MatchResult(Guid.NewGuid(), MatchState.Finished, new[]
{
    new MatchPlayerResult("Kodiak", true, 1610, 1626, new PlayerStats(8420, 48600, 45100, 61, 22, 37, 17, 3, 9), null, Army.Usa, 2),
    new MatchPlayerResult("Viper", true, 1480, 1496, new PlayerStats(6150, 39250, 38900, 48, 19, 25, 14, 2, 4), null, Army.UsaAirForce, 4),
    new MatchPlayerResult("Mirage", false, 1455, 1439, new PlayerStats(4310, 31800, 31700, 52, 41, 18, 13, 9, 1), null, Army.China, 1),
    new MatchPlayerResult("Bastion", false, 1390, 1374, new PlayerStats(2980, 27400, 26100, 39, 30, 12, 12, 11, 0), null, Army.Gla, 3),
});
Capture("6-results", new ResultsViewModel(shell, result, "Viper"), topBar: false);

// 6c. The numbers of a player through the match: a click on his row opens the charts
static IReadOnlyList<PlayerStats> Through(PlayerStats end, int points, int seed)
{
    var random = new Random(seed);
    var timeline = new List<PlayerStats>();
    for (int i = 0; i < points; ++i)
    {
        // Slow at first, faster in the middle, with the bumps of a real game.
        double t = (double)i / (points - 1);
        double share = Math.Clamp(t * t * (3 - 2 * t) + (random.NextDouble() - 0.5) * 0.03 * Math.Sin(t * Math.PI), 0, 1);
        int Of(int value) => (int)(value * (i == points - 1 ? 1 : share));
        timeline.Add(new PlayerStats(Of(end.Score), Of(end.MoneyEarned), Of(end.MoneySpent), Of(end.UnitsBuilt), Of(end.UnitsLost),
            Of(end.UnitsDestroyed), Of(end.BuildingsBuilt), Of(end.BuildingsLost), Of(end.BuildingsDestroyed)));
    }
    return timeline;
}
var withTimelines = result with
{
    Players = result.Players.Select((p, i) => p with { Timeline = Through(p.Stats!, 109, i) }).ToList(),
};
var charts = new ResultsViewModel(shell, withTimelines, "Viper");
charts.Rows[1].IsExpanded = true;
Capture("6c-results-charts", charts, topBar: false);

// 6b. A game against bots that the person gave up
var botResult = new MatchResult(Guid.NewGuid(), MatchState.Finished, new[]
{
    new MatchPlayerResult("Viper", false, 1480, 1480, new PlayerStats(3100, 21000, 19500, 31, 17, 9, 11, 4, 2), null, Army.Usa, 2),
    new MatchPlayerResult("", true, 0, 0, new PlayerStats(5200, 30000, 28000, 44, 9, 17, 14, 2, 4), BotDifficulty.Hard, Army.GlaToxin, 1),
}, Rated: false);
Capture("6b-results-bots", new ResultsViewModel(shell, botResult, "Viper"), topBar: false);

// 7. The settings of the game, opened from the menu of a match
var gameSettings = new Dictionary<string, int>
{
    ["MusicVolume"] = 40, ["SFXVolume"] = 80, ["VoiceVolume"] = 70, ["ScrollFactor"] = 60, ["Gamma"] = 55,
    ["UseAlternateMouse"] = 0, ["UseDoubleClickAttackMove"] = 1, ["Retaliation"] = 1,
};
var settingsPage = new SettingsViewModel(shell, gameSettings, overMatch: true);
for (int i = 0; i < settingsPage.Sections.Count; ++i)
{
    settingsPage.Section = settingsPage.Sections[i];
    Capture($"7-settings-{i + 1}", settingsPage, topBar: false);
}
// The picture section with the list of the detail level open.
settingsPage.Section = settingsPage.Sections[1];
Capture("7b-settings-choice-open", settingsPage, topBar: false,
    before: window => window.GetVisualDescendants().OfType<Avalonia.Controls.ComboBox>().First().IsDropDownOpen = true);
// The picture section on the ultrawide screen of 3440 x 1440, as the game shows it, with the list
// of the detail level open.
Capture("7d-settings-ultrawide", settingsPage, topBar: false, screen: new PixelSize(3440, 1440));
Capture("7e-settings-choice-open-ultrawide", settingsPage, topBar: false, screen: new PixelSize(3440, 1440),
    before: window => window.GetVisualDescendants().OfType<Avalonia.Controls.ComboBox>().First().IsDropDownOpen = true);
// The pointer over the section that shows: it keeps its line.
Capture("7c-settings-section-hover", settingsPage, topBar: false,
    before: Hover<Avalonia.Controls.Button>(b => b.Classes.Contains("section") && b.Classes.Contains("active")));

// 8. The players of the running match, opened from the player list button
var players = new MatchPlayersViewModel(shell, ticket.MatchId, "Destruction Station ×4");
Dispatcher.UIThread.RunJobs();
Capture("8-match-players", players, topBar: false);
players.Dispose();

// The chat of the match so far: beside the menu and the pause, and on its own page.
shell.MatchChat.Add(new MatchChatLine("Kodiak", "going center, cover the right", MatchChatAudience.Allies, GameText.ColorOf(2)));
shell.MatchChat.Add(new MatchChatLine("Mirage", "gl hf", MatchChatAudience.Everyone, GameText.ColorOf(1)));
shell.MatchChat.Add(new MatchChatLine("Viper", "got it, building patriots", MatchChatAudience.Allies, GameText.ColorOf(4)));

// 9. The menu of the match, opened with Esc
Capture("9-match-menu", new MatchMenuViewModel(shell, ticket.MatchId, "Destruction Station ×4", spectator: false), topBar: false);

// 9b. Kodiak asks for a pause: the menu of the others agrees to it
var pauseMenu = new MatchMenuViewModel(shell, ticket.MatchId, "Destruction Station ×4", spectator: false);
pauseMenu.Update(new WaitingState(true, Array.Empty<WaitingPlayer>(), new PauseVote(2, "Kodiak", 24, 1, 3, false)));
Capture("9b-match-menu-pause", pauseMenu, topBar: false);

// The match waits for two players who lost the connection; the player voted to wait for one.
var waitingState = new WaitingState(true, new[]
{
    new WaitingPlayer(2, 154, 0, 1, 2, false, true, 2, 26, "#F05050", "Kodiak"),
    new WaitingPlayer(5, 41, 1, 0, 2, false, false, 3, 219, "#50A0F0", "Mirage"),
});
Capture("12-match-waiting", new MatchWaitingViewModel(shell, ticket.MatchId, "Destruction Station ×4", false, waitingState), topBar: false);

// 12b. The players agreed to the pause that Kodiak asked for; one of three wants to go on already
var agreedPause = new WaitingState(true, Array.Empty<WaitingPlayer>(), null, new PauseVote(2, "Kodiak", 47, 1, 3, false));
Capture("12b-match-paused", new MatchWaitingViewModel(shell, ticket.MatchId, "Destruction Station ×4", false, agreedPause), topBar: false);

// 13. Linux without Zero Hour from Steam: Proton or Wine, and Proton downloading
var runner = new RunnerSetupViewModel("/tmp", new AppSettings(), new RunnerProbe(false, null, null, true, "/usr/bin/wine"));
void CaptureRunner(string name)
{
    var window = new Lobby.Client.Views.RunnerWindow { DataContext = runner };
    window.Show();
    Dispatcher.UIThread.RunJobs();
    window.CaptureRenderedFrame()?.Save(Path.Combine(output, name + ".png"));
    window.Close();
    Console.WriteLine(name);
}
CaptureRunner("13-linux-runner");
runner.Busy = true;
runner.StepText = Loc.F("Runner.Downloading", "GE-Proton11-11", "212 MB", "565 MB");
runner.StepUnknown = false;
runner.Fraction = 0.375;
CaptureRunner("13b-linux-runner-download");

// 14. The game window crashed and took the lobby with it: a window of its own sends the report
var crash = new CrashViewModel(new AppSettings(), null);
crash.Report.Note = "The game closed when the second player came in.";
var crashWindow = new Lobby.Client.Views.CrashWindow { DataContext = crash };
crashWindow.Show();
Dispatcher.UIThread.RunJobs();
crashWindow.CaptureRenderedFrame()?.Save(Path.Combine(output, "14-crash-window.png"));
crashWindow.Close();
Console.WriteLine("14-crash-window");

// 10. The chat of the match, opened with Enter
var chat = new MatchChatViewModel(shell, ticket.MatchId, spectator: false, toAllies: true, shell.MatchChat) { Text = "general in a minute" };
Capture("10-match-chat", chat, topBar: false);
// The pointer over the chosen pill: it stays chosen.
Capture("10b-match-chat-pill-hover", chat, topBar: false,
    before: Hover<Avalonia.Controls.Primitives.ToggleButton>(b => b.Classes.Contains("pill") && b.IsChecked == true));
chat.Dispose();


/// <summary>Stands in for the lobby service: the screenshots need no server.</summary>
internal sealed class SampleApi : ILobbyApi
{
#pragma warning disable CS0067 // The samples raise no events.
    public event Action<IReadOnlyList<RoomInfo>>? RoomsChanged;
    public event Action<RoomInfo>? RoomChanged;
    public event Action<Guid>? RoomClosed;
    public event Action<ChatMessage>? Chat;
    public event Action<IReadOnlyList<string>>? PresenceChanged;
    public event Action<IReadOnlyList<MatchInfo>>? MatchesChanged;
    public event Action<GameTicket>? GameStarting;
    public event Action<MatchInfo>? MatchChanged;
    public event Action<MatchResult>? MatchEnded;
    public event Action<ServerCapacity>? ServersChanged;
    public event Action<bool>? ConnectionChanged;
#pragma warning restore CS0067

    public Task<bool> IsServerOnlineAsync() => Task.FromResult(true);
    public Task<IReadOnlyList<RegionInfo>> GetRegionsAsync() => Task.FromResult<IReadOnlyList<RegionInfo>>(Array.Empty<RegionInfo>());
    public Task<IReadOnlyList<MapInfo>> GetMapsAsync() => Task.FromResult<IReadOnlyList<MapInfo>>(Array.Empty<MapInfo>());
    public Task<AuthResponse> LoginAsync(string login, string password, bool remember) => throw new NotSupportedException();
    public Task<AuthResponse> RegisterAsync(string login, string password) => throw new NotSupportedException();
    public Task ConnectAsync(string token) => Task.CompletedTask;
    public Task LogoutAsync() => Task.CompletedTask;
    public Task<LobbyState> GetStateAsync() => throw new NotSupportedException();
    public Task<RoomInfo> CreateRoomAsync(CreateRoomRequest request) => throw new NotSupportedException();
    public Task<RoomInfo> JoinRoomAsync(Guid roomId, string? password) => throw new NotSupportedException();
    public Task LeaveRoomAsync() => Task.CompletedTask;
    public Task<RoomInfo> ChangeSlotAsync(SlotChange change) => throw new NotSupportedException();
    public Task<RoomInfo> SetReadyAsync(bool ready) => throw new NotSupportedException();
    public Task DownloadMapFileAsync(string mapId, string fileName, Stream destination, IProgress<long>? progress) => throw new NotSupportedException();
    public Task<RoomInfo> SetBotAsync(int slot, BotDifficulty? difficulty) => throw new NotSupportedException();
    public Task<RoomInfo> SetMapAsync(string mapId) => throw new NotSupportedException();
    public Task<RoomInfo> SetSettingsAsync(RoomSettings settings) => throw new NotSupportedException();
    public Task SetMapProgressAsync(int percent) => Task.CompletedTask;
    public Task<bool> AbandonMatchAsync() => Task.FromResult(true);
    public Task<RoomInfo> ChangeBotAsync(int slot, SlotChange change) => throw new NotSupportedException();
    public Task<Guid> StartGameAsync() => throw new NotSupportedException();
    public Task<GameTicket> SpectateAsync(Guid matchId) => throw new NotSupportedException();
    public Task<IReadOnlyList<MatchPlayerStatus>> GetMatchPlayersAsync(Guid matchId) => Task.FromResult<IReadOnlyList<MatchPlayerStatus>>(new[]
    {
        new MatchPlayerStatus("Viper", null, Army.UsaAirForce, 0, 0, MatchPlayerState.Playing),
        new MatchPlayerStatus("Kodiak", null, Army.ChinaTank, 1, 0, MatchPlayerState.Lost),
        new MatchPlayerStatus("", BotDifficulty.Hard, Army.GlaToxin, 2, 1, MatchPlayerState.Playing),
        new MatchPlayerStatus("", BotDifficulty.Hard, Army.ChinaInfantry, 3, 1, MatchPlayerState.Defeated),
    });
    public Task<GameTicket> RejoinAsync() => throw new NotSupportedException();
    public Task SendChatAsync(string channel, string text) => Task.CompletedTask;
    public Task<string> SendReportAsync(string zipPath, string note) => throw new NotSupportedException();
}
