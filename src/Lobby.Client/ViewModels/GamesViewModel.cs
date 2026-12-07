using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lobby.Client.Services;
using Lobby.Contracts;

namespace Lobby.Client.ViewModels;

/// <summary>A start position on the map, as shares of its width and height from the top left: which player, if any, starts there.</summary>
public sealed record MapMarker(int Number, double X, double Y, string Color, bool Taken);

public static class MapLayout
{
    /// <summary>
    /// The start positions of the map as the game has them. Without the map in the game folder, a
    /// sketch spreads them over the corners and edges, which is close for most maps.
    /// </summary>
    public static IReadOnlyList<MapMarker> Markers(int count, IReadOnlyDictionary<int, int> colorByStart, Services.MapPicture? picture = null)
    {
        (double X, double Y)[] spots =
        {
            (0.10, 0.14), (0.86, 0.80), (0.86, 0.14), (0.10, 0.80),
            (0.48, 0.08), (0.48, 0.86), (0.06, 0.47), (0.90, 0.47),
        };
        var markers = new List<MapMarker>();
        for (int i = 0; i < count; ++i)
        {
            (double x, double y) = spots[i % spots.Length];
            if (count > spots.Length)
            {
                // Larger maps are made of maps for eight, side by side: eight starts in each quarter.
                int quarter = i / spots.Length;
                x = (quarter % 2 + x) / 2;
                y = (quarter / 2 % 2 + y) / 2;
            }
            x += 0.04;
            y += 0.06;
            if (picture is not null && i < picture.Starts.Count)
                (x, y) = (picture.Starts[i].X, picture.Starts[i].Y);
            bool taken = colorByStart.TryGetValue(i, out int color);
            // A player of a random color takes the position in a gray that the number reads on.
            markers.Add(new MapMarker(i + 1, x, y, !taken ? "#D3D9E0" : color >= 0 ? GameText.ColorOf(color) : "#8A95A3", taken));
        }
        return markers;
    }
}

public sealed class RoomItem : ObservableObject
{
    public RoomItem(RoomInfo info)
    {
        Info = info;
    }

    public RoomInfo Info { get; private set; }

    /// <summary>The room changed on the server: the row shows it in place.</summary>
    public void Update(RoomInfo info)
    {
        if (Equals(info, Info))
            return;
        Info = info;
        OnPropertyChanged(string.Empty);
    }

    public string Name => Info.Name;

    public string Host => Info.Host;

    public string MapName => Info.MapName;

    public string PlayersText => $"{Info.Players} / {Info.MaxPlayers}";

    public bool IsFull => Info.Players >= Info.MaxPlayers;

    public bool HasPassword => Info.HasPassword;

    public double PlayersOpacity => IsFull ? 0.55 : 1.0;
}

public sealed partial class MatchItem : ObservableObject
{
    public MatchItem(MatchInfo info)
    {
        Info = info;
    }

    public MatchInfo Info { get; }

    public string Name => Info.Name;

    public string Players => string.Join(" — ", Info.Players);

    public string Details => $"{Info.MapName} · {State}" + (Info.Spectators > 0 ? Loc.F("Games.Watching", Info.Spectators) : "") + (Info.CanSpectate ? "" : Loc.T("Games.NoWatching"));

    public bool CanWatch => Info.CanSpectate;

    public string MapName => Info.MapName;

    public string PlayersCount => Info.Players.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public string StateText => State + (Info.Spectators > 0 ? Loc.F("Games.Watching", Info.Spectators) : "");

    private string State => Info.State switch
    {
        MatchState.Starting => Loc.T("Games.MatchStarting"),
        MatchState.Running => Loc.T("Games.MatchRunning"),
        MatchState.Paused => Loc.T("Games.MatchPaused"),
        _ => "",
    };
}

public sealed class MapChoice
{
    public MapChoice(MapInfo info)
    {
        Info = info;
    }

    public MapInfo Info { get; }

    public string Display => $"{Info.Name} · {GameText.Players(Info.MaxPlayers)}";
}

/// <summary>Open rooms, a new room, and running games to watch.</summary>
public sealed partial class GamesViewModel : ViewModelBase
{
    private readonly ShellViewModel _shell;
    private List<RoomInfo> _rooms = new();

    public GamesViewModel(ShellViewModel shell)
    {
        _shell = shell;
    }

    public ObservableCollection<RoomItem> Rooms { get; } = new();

    public ObservableCollection<MatchItem> Matches { get; } = new();

    public ObservableCollection<MapChoice> Maps { get; } = new();

    public IReadOnlyList<int> CashOptions { get; } = new[] { 5000, 10000, 20000, 50000 };

    [ObservableProperty]
    private string _search = "";

    [ObservableProperty]
    private bool _hideFull;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(SelectedTitle), nameof(SelectedDetails), nameof(SelectedPlayers),
        nameof(SelectedMarkers), nameof(SelectedSettings), nameof(SelectedHasPassword), nameof(CanJoin), nameof(JoinText))]
    private RoomItem? _selected;

    [ObservableProperty]
    private string _joinPassword = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDetails))]
    private bool _isCreating;

    [ObservableProperty]
    private string _newName = "";

    [ObservableProperty]
    private MapChoice? _newMap;

    [ObservableProperty]
    private string _newPassword = "";

    [ObservableProperty]
    private int _newCash = 10000;

    [ObservableProperty]
    private bool _newLimitSuperweapons;

    [ObservableProperty]
    private bool _newAllowSpectators = true;

    [ObservableProperty]
    private bool _newSpectatorDelay = true;

    /// <summary>The new lobby is a rated one, until a bot comes in.</summary>
    [ObservableProperty]
    private bool _newRated = true;

    [ObservableProperty]
    private bool _noRooms = true;

    [ObservableProperty]
    private bool _noMatches = true;

    public bool ShowDetails => !IsCreating;

    public bool HasSelection => Selected is not null;

    public string SelectedTitle => Selected?.Name ?? Loc.T("Games.ChooseRoom");

    public string SelectedDetails => Selected is null ? "" : Loc.F("Games.SelectedDetails", Selected.MapName, Selected.Host);

    public IReadOnlyList<SlotInfo> SelectedPlayers => Selected?.Info.Slots.Where(s => s.State == SlotState.Player).ToList() ?? new List<SlotInfo>();

    public IReadOnlyList<MapMarker> SelectedMarkers => Selected is null
        ? MapLayout.Markers(0, new Dictionary<int, int>())
        : MapLayout.Markers(Selected.Info.MaxPlayers, Selected.Info.Slots.Where(s => s.State == SlotState.Player && s.StartPosition >= 0)
            .ToDictionary(s => s.StartPosition, s => s.Color), SelectedPicture);

    /// <summary>The picture of the map of the selected room, once the game folder gave it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedMarkers))]
    private MapPicture? _selectedPicture;

    /// <summary>The map of the new room, as it looks.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewMapMarkers))]
    private MapPicture? _newMapPicture;

    public IReadOnlyList<MapMarker> NewMapMarkers => NewMap is null ? Array.Empty<MapMarker>()
        : MapLayout.Markers(NewMap.Info.MaxPlayers, new Dictionary<int, int>(), NewMapPicture);

    partial void OnSelectedChanged(RoomItem? value) => _ = ShowSelectedPictureAsync(value?.Info.MapId);

    partial void OnNewMapChanged(MapChoice? value) => _ = ShowNewMapPictureAsync(value?.Info);

    private async Task ShowSelectedPictureAsync(string? mapId)
    {
        MapInfo? map = mapId is null ? null : _shell.FindMap(mapId);
        if (map is null)
        {
            SelectedPicture = null;
            return;
        }
        MapPicture? picture = await PictureOfAsync(map);
        if (Selected?.Info.MapId == mapId)
            SelectedPicture = picture;
    }

    /// <summary>The picture of the map; a custom map comes from the lobby first, as small as it is.</summary>
    private async Task<MapPicture?> PictureOfAsync(MapInfo map)
    {
        if (!_shell.Maps.IsInstalled(map))
        {
            try
            {
                await _shell.Maps.EnsureAsync(map);
            }
            catch (LobbyApiException exception)
            {
                ClientLog.Write($"The map {map.Id} did not download for its picture: {exception.Message}");
            }
        }
        return await _shell.MapArt.GetAsync(map);
    }

    private async Task ShowNewMapPictureAsync(MapInfo? map)
    {
        OnPropertyChanged(nameof(NewMapMarkers));
        if (map is null)
        {
            NewMapPicture = null;
            return;
        }
        MapPicture? picture = await PictureOfAsync(map);
        if (NewMap?.Info.Id == map.Id)
            NewMapPicture = picture;
    }

    public string SelectedSettings => Selected is null ? "" :
        Loc.F("Games.SelectedSettings", GameText.Number(Selected.Info.Settings.StartingCash),
            Selected.Info.Settings.LimitSuperweapons ? Loc.T("Common.Limited") : Loc.T("Common.Unlimited"), GameText.Spectators(Selected.Info.Settings));

    public bool SelectedHasPassword => Selected?.HasPassword == true;

    public bool CanJoin => Selected is not null && !Selected.IsFull && !Selected.Info.InGame;

    public string JoinText => Selected is null ? Loc.T("Games.Join") : Selected.IsFull ? Loc.T("Games.RoomFull") : Selected.Info.InGame ? Loc.T("Loading.Starting") : Loc.T("Games.Join");

    private static string RegionName(string id) => id;

    partial void OnSearchChanged(string value) => Refilter();

    // The list sorts by the map or by the players, a click on the column, again the other way round.
    private string _sort = "";
    private bool _descending;

    public string MapHeader => Loc.T("Col.Map") + Arrow("map");

    public string PlayersHeader => Loc.T("Col.Players") + Arrow("players");

    private string Arrow(string column) => _sort != column ? "" : _descending ? " ▼" : " ▲";

    [RelayCommand]
    private void SortBy(string column)
    {
        _descending = _sort == column ? !_descending : column == "players";
        _sort = column;
        OnPropertyChanged(nameof(MapHeader));
        OnPropertyChanged(nameof(PlayersHeader));
        Refilter();
    }

    private IEnumerable<T> Sorted<T>(IEnumerable<T> items, Func<T, string> map, Func<T, int> players)
    {
        if (_sort == "map")
            return _descending ? items.OrderByDescending(map, StringComparer.OrdinalIgnoreCase) : items.OrderBy(map, StringComparer.OrdinalIgnoreCase);
        if (_sort == "players")
            return _descending ? items.OrderByDescending(players) : items.OrderBy(players);
        return items;
    }

    partial void OnHideFullChanged(bool value) => Refilter();

    /// <summary>The running matches are rows of the list, under the rooms, unless the player hides them.</summary>
    [ObservableProperty]
    private bool _hidePlaying;

    public ObservableCollection<MatchItem> ShownMatches { get; } = new();

    partial void OnHidePlayingChanged(bool value) => RefilterMatches();

    private void RefilterMatches()
    {
        ShownMatches.Clear();
        if (!HidePlaying)
        {
            foreach (MatchItem match in Sorted(Matches.Where(m => Search.Length == 0
                || m.Players.Contains(Search, StringComparison.OrdinalIgnoreCase)
                || m.MapName.Contains(Search, StringComparison.OrdinalIgnoreCase)), m => m.MapName, m => m.Info.Players.Count))
                ShownMatches.Add(match);
        }
        NoRooms = Rooms.Count == 0 && ShownMatches.Count == 0;
    }

    public void SetRooms(IReadOnlyList<RoomInfo> rooms, HomeViewModel home)
    {
        _rooms = rooms.ToList();
        Refilter();
        home.SetCounts(_rooms.Count, Matches.Count);
    }

    public void SetMatches(IReadOnlyList<MatchInfo> matches, HomeViewModel home)
    {
        Matches.Clear();
        foreach (MatchInfo match in matches)
            Matches.Add(new MatchItem(match));
        NoMatches = Matches.Count == 0;
        RefilterMatches();
        home.SetCounts(_rooms.Count, Matches.Count);
    }

    // The rows change in place: the list keeps where it is scrolled and what is selected, and only
    // the rows of rooms that changed are drawn again. Clearing it at every change of any room made
    // the list jump back to the top under the mouse.
    private void Refilter()
    {
        List<RoomInfo> shown = _rooms.Where(room => (Search.Length == 0
                || room.Name.Contains(Search, StringComparison.OrdinalIgnoreCase)
                || room.Host.Contains(Search, StringComparison.OrdinalIgnoreCase)
                || room.MapName.Contains(Search, StringComparison.OrdinalIgnoreCase))
            && !(HideFull && room.Players >= room.MaxPlayers)).ToList();
        shown = Sorted(shown, room => room.MapName, room => room.Players).ToList();
        var ids = shown.Select(room => room.Id).ToHashSet();
        for (int i = Rooms.Count - 1; i >= 0; --i)
        {
            if (!ids.Contains(Rooms[i].Info.Id))
                Rooms.RemoveAt(i);
        }
        for (int i = 0; i < shown.Count; ++i)
        {
            RoomInfo room = shown[i];
            int at = -1;
            for (int j = i; j < Rooms.Count; ++j)
            {
                if (Rooms[j].Info.Id == room.Id)
                {
                    at = j;
                    break;
                }
            }
            if (at < 0)
            {
                Rooms.Insert(i, new RoomItem(room));
                continue;
            }
            if (at != i)
                Rooms.Move(at, i);
            Rooms[i].Update(room);
        }
        RefilterMatches();
        if (Selected is null || !Rooms.Contains(Selected))
            Selected = Rooms.FirstOrDefault();
        else
            ShowSelection();
    }

    /// <summary>The selected room changed on the server, not the selection: its details show it.</summary>
    private void ShowSelection()
    {
        foreach (string property in new[] { nameof(SelectedTitle), nameof(SelectedDetails), nameof(SelectedPlayers), nameof(SelectedMarkers),
            nameof(SelectedSettings), nameof(SelectedHasPassword), nameof(CanJoin), nameof(JoinText) })
            OnPropertyChanged(property);
    }

    /// <summary>The maps that the lobby took since the list came, as custom maps that it got with an update.</summary>
    public async Task RefreshMapsAsync()
    {
        try
        {
            foreach (MapInfo map in await _shell.Api.GetMapsAsync())
            {
                if (Maps.All(m => m.Info.Id != map.Id))
                    Maps.Add(new MapChoice(map));
            }
        }
        catch (LobbyApiException exception)
        {
            ClientLog.Write("The list of maps did not come: " + exception.Message);
        }
    }

    public async Task LoadMapsAsync()
    {
        if (Maps.Count > 0)
            return;
        try
        {
            foreach (MapInfo map in await _shell.Api.GetMapsAsync())
                Maps.Add(new MapChoice(map));
            NewMap = Maps.FirstOrDefault(m => m.Info.Id == "tournament-desert") ?? Maps.FirstOrDefault();
        }
        catch (LobbyApiException exception)
        {
            _shell.ShowNotice(exception.Message);
        }
    }

    [RelayCommand]
    private void ToggleCreate()
    {
        IsCreating = !IsCreating;
        if (IsCreating && NewName.Length == 0)
            NewName = Loc.F("Games.DefaultName", _shell.Me?.Login);
    }

    [RelayCommand]
    private Task CreateAsync() => _shell.RunAsync(async () =>
    {
        if (NewMap is null)
            return;
        string region = await _shell.EnsureRegionAsync();
        RoomInfo room = await _shell.Api.CreateRoomAsync(new CreateRoomRequest(NewName.Trim(), NewMap.Info.Id, region,
            NewPassword.Length == 0 ? null : NewPassword, new RoomSettings(NewCash, NewLimitSuperweapons, NewAllowSpectators, NewSpectatorDelay, NewRated)));
        IsCreating = false;
        _shell.OpenRoom(room);
    });

    [RelayCommand]
    private Task JoinAsync() => _shell.RunAsync(async () =>
    {
        if (Selected is null)
            return;
        RoomInfo room = await _shell.Api.JoinRoomAsync(Selected.Info.Id, Selected.HasPassword ? JoinPassword : null);
        JoinPassword = "";
        _shell.OpenRoom(room);
    });

    [RelayCommand]
    private Task WatchAsync(MatchItem match) => _shell.RunAsync(async () =>
    {
        GameTicket ticket = await _shell.Api.SpectateAsync(match.Info.Id);
        _shell.StartGame(ticket, null);
    });
}
