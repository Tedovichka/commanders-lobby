using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lobby.Client.Services;
using Lobby.Contracts;

namespace Lobby.Client.ViewModels;

public sealed record ArmyOption(Army Army, string Name);

public sealed record ColorOption(int Index, string Name, string Hex)
{
    public Avalonia.Media.IBrush Brush => Avalonia.Media.Brush.Parse(Hex);
}

public sealed record NumberOption(int Value, string Name);

public sealed record DifficultyOption(BotDifficulty Difficulty, string Name);

/// <summary>The choices of the slots in the language of the client, made once for each language.</summary>
public sealed class SlotChoices
{
    private static SlotChoices? s_current;

    private SlotChoices(UiLanguage language)
    {
        Language = language;
        Armies = GameText.Armies.Select(a => new ArmyOption(a, GameText.ArmyName(a))).ToList();
        Colors = new[] { new ColorOption(-1, Loc.T("Common.Random"), "#4A5563") }
            .Concat(GameText.ColorHex.Select((hex, i) => new ColorOption(i, GameText.ColorName(i), hex))).ToList();
        Difficulties = Enum.GetValues<BotDifficulty>().Select(d => new DifficultyOption(d, GameText.BotName(d))).ToList();
    }

    public UiLanguage Language { get; }

    public IReadOnlyList<ArmyOption> Armies { get; }

    public IReadOnlyList<ColorOption> Colors { get; }

    public IReadOnlyList<DifficultyOption> Difficulties { get; }

    public static SlotChoices Current
    {
        get
        {
            SlotChoices? current = s_current;
            if (current is null || current.Language != Loc.Instance.Language)
                s_current = current = new SlotChoices(Loc.Instance.Language);
            return current;
        }
    }
}

/// <summary>One of the eight slots. The player's own slot has choices, the others only show.</summary>
public sealed partial class SlotRow : ObservableObject
{
    private readonly RoomViewModel? _room;
    private readonly bool _ready;
    private readonly SlotChoices _choices;

    public SlotRow(SlotInfo slot, bool mine, bool hostViews, RoomViewModel? room, int maxPlayers)
    {
        Slot = slot;
        IsMine = mine;
        _hostViews = hostViews;
        _room = room;
        _choices = SlotChoices.Current;
        _difficulty = DifficultyOptions.First(d => d.Difficulty == slot.Bot);
        TeamOptions = new[] { new NumberOption(-1, "—") }.Concat(Enumerable.Range(0, 4).Select(t => new NumberOption(t, Loc.F("Room.Team", t + 1)))).ToList();
        StartOptions = new[] { new NumberOption(-1, Loc.T("Common.Random")) }.Concat(Enumerable.Range(0, maxPlayers).Select(s => new NumberOption(s, (s + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)))).ToList();
        _army = ArmyOptions.First(a => a.Army == slot.Army);
        _color = ColorOptions.First(c => c.Index == slot.Color);
        _team = TeamOptions.First(t => t.Value == slot.Team);
        _start = StartOptions.FirstOrDefault(s => s.Value == slot.StartPosition) ?? StartOptions[0];
        _ready = true;
    }

    public SlotInfo Slot { get; }

    public bool IsMine { get; }

    private readonly bool _hostViews;

    /// <summary>Whether this row shows the slot as it would be made now, so the list keeps it.</summary>
    public bool Shows(SlotInfo slot, bool mine, bool hostViews, int maxPlayers) =>
        slot == Slot && mine == IsMine && hostViews == _hostViews && maxPlayers == StartOptions.Count - 1 && _choices == SlotChoices.Current;

    public bool IsBot => Slot.State == SlotState.Bot;

    /// <summary>The viewer may change this slot: their own, or a bot when they host.</summary>
    public bool IsEditable => IsMine || (IsBot && _hostViews);

    public bool IsOther => !IsEditable;

    public bool CanEditBot => IsBot && _hostViews;

    public bool CanAddBot => Slot.State == SlotState.Open && _hostViews;

    public bool ShowName => !CanEditBot && !CanAddBot;

    /// <summary>A person or a bot takes the slot.</summary>
    public bool IsPlayer => Slot.State is SlotState.Player or SlotState.Bot;

    public string Number => (Slot.Index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

    public string Name => Slot.State switch
    {
        SlotState.Player => Slot.Login ?? "",
        SlotState.Bot => GameText.BotName(Slot.Bot),
        SlotState.Open => Loc.T("Room.Open"),
        _ => Loc.T("Room.Closed"),
    };

    public bool IsHost => Slot.IsHost;

    public double NameOpacity => IsPlayer ? 1.0 : 0.6;

    public string ArmyText => IsPlayer ? GameText.ArmyName(Slot.Army) : "—";

    public string ColorHex => IsPlayer ? GameText.ColorOf(Slot.Color) : "Transparent";

    public Avalonia.Media.IBrush ColorBrush => Avalonia.Media.Brush.Parse(ColorHex);

    public string TeamText => IsPlayer && Slot.Team >= 0 ? Loc.F("Room.Team", Slot.Team + 1) : "—";

    public string StartText => IsPlayer && Slot.StartPosition >= 0 ? (Slot.StartPosition + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) : (IsPlayer ? Loc.T("Common.Random") : "—");

    /// <summary>A player who still downloads the custom map, as everybody in the room sees.</summary>
    public bool DownloadsMap => IsPlayer && !IsBot && Slot.MapProgress < 100;

    public string Status => !IsPlayer ? "" : IsBot ? Loc.T("Room.Bot") : DownloadsMap ? Loc.F("Room.MapLoading", Slot.MapProgress)
        : Slot.IsHost ? Loc.T("Room.Host") : Slot.Ready ? Loc.T("Room.Ready") : Loc.T("Room.NotReady");

    public bool StatusGood => IsPlayer && !Slot.IsHost && Slot.Ready && !IsBot && !DownloadsMap;

    public bool StatusHost => IsPlayer && Slot.IsHost;

    public bool StatusWaiting => IsPlayer && (DownloadsMap || (!Slot.IsHost && (!Slot.Ready || IsBot)));

    public IReadOnlyList<ArmyOption> ArmyOptions => _choices.Armies;

    public IReadOnlyList<ColorOption> ColorOptions => _choices.Colors;

    public IReadOnlyList<DifficultyOption> DifficultyOptions => _choices.Difficulties;

    public IReadOnlyList<NumberOption> TeamOptions { get; }

    public IReadOnlyList<NumberOption> StartOptions { get; }

    [ObservableProperty]
    private ArmyOption _army;

    [ObservableProperty]
    private ColorOption _color;

    [ObservableProperty]
    private NumberOption _team;

    [ObservableProperty]
    private NumberOption _start;

    [ObservableProperty]
    private DifficultyOption _difficulty;

    partial void OnDifficultyChanged(DifficultyOption value)
    {
        if (_ready && CanEditBot && _room is not null)
            _ = _room.SetBotAsync(Slot.Index, value.Difficulty);
    }

    [RelayCommand]
    private Task AddBot() => _room?.SetBotAsync(Slot.Index, BotDifficulty.Hard) ?? Task.CompletedTask;

    [RelayCommand]
    private Task RemoveBot() => _room?.SetBotAsync(Slot.Index, null) ?? Task.CompletedTask;

    partial void OnArmyChanged(ArmyOption value) => Change(new SlotChange(Army: value.Army));

    partial void OnColorChanged(ColorOption value) => Change(new SlotChange(Color: value.Index));

    partial void OnTeamChanged(NumberOption value) => Change(new SlotChange(Team: value.Value));

    partial void OnStartChanged(NumberOption value) => Change(new SlotChange(StartPosition: value.Value));

    private void Change(SlotChange change)
    {
        if (!_ready || _room is null)
            return;
        if (IsMine)
            _ = _room.ChangeSlotAsync(change);
        else if (CanEditBot)
            _ = _room.ChangeBotAsync(Slot.Index, change);
    }
}

/// <summary>A room before its game: slots, the map, settings, chat, ready and start.</summary>
public sealed partial class RoomViewModel : ViewModelBase
{
    private readonly ShellViewModel _shell;
    private RoomInfo _room;

    public RoomViewModel(ShellViewModel shell, RoomInfo room)
    {
        _shell = shell;
        _room = room;
        Apply(room);

    }

    /// <summary>The starting cash the host can pick.</summary>
    public IReadOnlyList<int> CashOptions => _shell.Games.CashOptions;

    // The settings of the match as the host edits them in the room; the guests read them as text.
    [ObservableProperty]
    private int _editCash;

    [ObservableProperty]
    private bool _editLimitSuperweapons;

    [ObservableProperty]
    private bool _editAllowSpectators;

    [ObservableProperty]
    private bool _editSpectatorDelay;

    [ObservableProperty]
    private bool _editRated;

    /// <summary>A bot in the room: the match is not rated, and the host cannot make it so.</summary>
    [ObservableProperty]
    private bool _hasBots;

    [ObservableProperty]
    private string _ratedText = "";

    private bool _showingSettings;

    partial void OnEditRatedChanged(bool value) => ChangeSettings();

    partial void OnEditCashChanged(int value) => ChangeSettings();

    partial void OnEditLimitSuperweaponsChanged(bool value) => ChangeSettings();

    partial void OnEditAllowSpectatorsChanged(bool value) => ChangeSettings();

    partial void OnEditSpectatorDelayChanged(bool value) => ChangeSettings();

    private void ChangeSettings()
    {
        if (_showingSettings || !IsHost)
            return;
        var settings = new RoomSettings(EditCash, EditLimitSuperweapons, EditAllowSpectators, EditSpectatorDelay, EditRated && !HasBots);
        if (settings != _room.Settings)
            _ = _shell.RunAsync(async () => Apply(await _shell.Api.SetSettingsAsync(settings)));
    }

    /// <summary>The maps the host can change to, as in the lobby of the game.</summary>
    public IReadOnlyList<MapChoice> Maps => _shell.Games.Maps;

    [ObservableProperty]
    private MapChoice? _map;

    private bool _showingMap;

    partial void OnMapChanged(MapChoice? value)
    {
        if (_showingMap || value is null || !IsHost || value.Info.Id == _room.MapId)
            return;
        string previous = _room.MapId;
        _ = _shell.RunAsync(async () =>
        {
            try
            {
                Apply(await _shell.Api.SetMapAsync(value.Info.Id));
            }
            catch
            {
                ShowMap(previous);
                throw;
            }
        });
    }

    private void ShowMap(string mapId)
    {
        _showingMap = true;
        Map = Maps.FirstOrDefault(m => m.Info.Id == mapId);
        _showingMap = false;
    }

    private Func<string> _mapStatus = () => "";

    /// <summary>How the download of the map goes, kept as how to say it, to say it again in another language.</summary>
    public string MapStatus => _mapStatus();

    public bool HasMapStatus => MapStatus.Length > 0;

    private void ShowMapStatus(Func<string> text)
    {
        _mapStatus = text;
        OnPropertyChanged(nameof(MapStatus));
        OnPropertyChanged(nameof(HasMapStatus));
    }

    /// <summary>The custom map downloads: a card in the middle of the room with its bar.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanBeReady))]
    private bool _isDownloadingMap;

    /// <summary>Ready only with the map: a player who downloads it cannot be.</summary>
    public bool CanBeReady => !IsDownloadingMap;

    /// <summary>The download of the map failed: the player may try again.</summary>
    [ObservableProperty]
    private bool _canRetryMap;

    [RelayCommand]
    private void RetryMap()
    {
        if (_shell.FindMap(_room.MapId) is MapInfo map && !_shell.Maps.IsInstalled(map))
            _ = DownloadMapAsync(map);
    }

    [ObservableProperty]
    private double _mapDownloadPercent;

    [ObservableProperty]
    private string _downloadingMapName = "";

    private int _reportedProgress = -1;

    // The others in the room see how far the download is, in steps of 5 percent.
    private void ReportProgress(int percent)
    {
        if (percent != 100 && _reportedProgress >= 0 && percent < _reportedProgress + 5)
            return;
        _reportedProgress = percent;
        _ = Task.Run(async () =>
        {
            try
            {
                await _shell.Api.SetMapProgressAsync(percent);
            }
            catch (LobbyApiException)
            {
            }
        });
    }

    private async Task DownloadMapAsync(MapInfo map)
    {
        void Report(string mapId, double share)
        {
            if (mapId != map.Id)
                return;
            MapDownloadPercent = Math.Clamp(share, 0, 1) * 100;
            ShowMapStatus(() => Loc.F("Room.MapProgress", MapDownloadPercent));
            ReportProgress((int)Math.Min(99, MapDownloadPercent));
        }
        ShowMapStatus(() => Loc.T("Room.MapDownload"));
        DownloadingMapName = map.Name;
        MapDownloadPercent = 0;
        CanRetryMap = false;
        IsDownloadingMap = true;
        _reportedProgress = -1;
        ReportProgress(0);
        _shell.Maps.Progress += Report;
        try
        {
            await _shell.Maps.EnsureAsync(map);
            ReportProgress(100);
            ShowMapStatus(() => Loc.T("Room.MapDownloaded"));
            // Its picture is in the game folder now.
            await ShowPictureAsync();
        }
        catch (LobbyApiException exception)
        {
            ShowMapStatus(() => exception.Message);
            CanRetryMap = true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Nothing else may end a download unseen: the lobby would wait for the map.
            ClientLog.Write($"The download of the map {map.Id} failed: {exception}");
            ShowMapStatus(() => Loc.F("Error.MapDownload", exception.Message));
            CanRetryMap = true;
        }
        finally
        {
            _shell.Maps.Progress -= Report;
            IsDownloadingMap = false;
        }
    }

    public Guid Id => _room.Id;

    public ObservableCollection<SlotRow> Slots { get; } = new();

    public ObservableCollection<ChatLine> Chat { get; } = new();

    [ObservableProperty]
    private string _title = "";

    [ObservableProperty]
    private string _subtitle = "";

    [ObservableProperty]
    private string _mapName = "";

    [ObservableProperty]
    private string _mapPlayers = "";

    [ObservableProperty]
    private IReadOnlyList<MapMarker> _markers = new List<MapMarker>();

    /// <summary>The picture of the map, once the game folder gave it; a custom map has it after its download.</summary>
    [ObservableProperty]
    private MapPicture? _picture;

    private string? _pictureMapId;

    private void ShowMarkers() =>
        Markers = MapLayout.Markers(_room.MaxPlayers, _room.Slots.Where(s => s.State is SlotState.Player or SlotState.Bot && s.StartPosition >= 0)
            .GroupBy(s => s.StartPosition).ToDictionary(g => g.Key, g => g.First().Color), Picture);

    /// <summary>The map of the room: downloaded if it is a custom one that is not here, its picture shown. A map that the
    /// lobby took after the player came in is not in the list of maps yet, which comes anew then.</summary>
    private async Task GetMapAsync(string mapId)
    {
        MapInfo? map = _shell.FindMap(mapId);
        if (map is null)
        {
            await _shell.Games.RefreshMapsAsync();
            if (_room.MapId != mapId)
                return;
            map = _shell.FindMap(mapId);
            if (map is null)
                ClientLog.Write($"The map {mapId} of the room is not in the list of maps of the lobby");
        }
        if (map is not null && !_shell.Maps.IsInstalled(map))
            await DownloadMapAsync(map);
        else
            await ShowPictureAsync();
    }

    private async Task ShowPictureAsync()
    {
        string mapId = _room.MapId;
        MapInfo? map = _shell.FindMap(mapId);
        MapPicture? picture = map is null ? null : await _shell.MapArt.GetAsync(map);
        if (_room.MapId != mapId)
            return;
        Picture = picture;
        ShowMarkers();
    }

    /// <summary>
    /// A click on a start position of the map, as in the game: a free one goes to the first player without a
    /// position whom this player places, themselves or, for the host, a bot, or else to themselves. A click
    /// on a position of one of those passes it on to the next of them without a position, so that clicks go
    /// round them. A right click (<see cref="ClearStartCommand"/>) takes the player off it.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanPickStart))]
    private async Task PickStart(int start)
    {
        SlotInfo? there = Occupant(start);
        if (there is not null)
        {
            SlotInfo? next = NextWithoutStart(there.Index + 1);
            await SetStartAsync(there, -1);
            if (next is not null)
                await SetStartAsync(next, start);
            return;
        }
        SlotInfo? player = NextWithoutStart(0) ?? MySlot();
        if (player is not null)
            await SetStartAsync(player, start);
    }

    private bool CanPickStart(int start)
    {
        if (start < 0 || start >= _room.MaxPlayers)
            return false;
        SlotInfo? there = Occupant(start);
        return there is null ? MySlot() is not null || NextWithoutStart(0) is not null : Places(there);
    }

    [RelayCommand(CanExecute = nameof(CanClearStart))]
    private Task ClearStart(int start)
    {
        SlotInfo? there = Occupant(start);
        return there is null ? Task.CompletedTask : SetStartAsync(there, -1);
    }

    private bool CanClearStart(int start) => Occupant(start) is SlotInfo there && Places(there);

    private SlotInfo? Occupant(int start) =>
        _room.Slots.FirstOrDefault(s => s.State is SlotState.Player or SlotState.Bot && s.StartPosition == start);

    /// <summary>Whether this player places the slot on the map: their own, and the bots for the host.</summary>
    private bool Places(SlotInfo slot) => slot == MySlot() || (IsHost && slot.State == SlotState.Bot);

    private SlotInfo? NextWithoutStart(int from) =>
        _room.Slots.Where(s => s.Index >= from && s.StartPosition < 0 && s.State is SlotState.Player or SlotState.Bot && Places(s))
            .OrderBy(s => s.Index).FirstOrDefault();

    private Task SetStartAsync(SlotInfo slot, int start) =>
        slot.State == SlotState.Bot ? ChangeBotAsync(slot.Index, new SlotChange(StartPosition: start)) : ChangeSlotAsync(new SlotChange(StartPosition: start));

    private SlotInfo? MySlot()
    {
        Guid me = _shell.Me?.Id ?? Guid.Empty;
        return _room.Slots.FirstOrDefault(s => s.State == SlotState.Player && s.UserId == me);
    }

    [ObservableProperty]
    private string _cash = "";

    [ObservableProperty]
    private string _superweapons = "";

    [ObservableProperty]
    private string _spectators = "";

    [ObservableProperty]
    private bool _isHost;

    [ObservableProperty]
    private bool _isGuest;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReadyText))]
    private bool _amReady;

    public string ReadyText => AmReady ? Loc.T("Room.NotReadyButton") : Loc.T("Room.ReadyButton");

    [ObservableProperty]
    private bool _canStart;

    [ObservableProperty]
    private string _startHint = "";

    [ObservableProperty]
    private string _chatText = "";

    public override void OnLanguageChanged()
    {
        Apply(_room);
        base.OnLanguageChanged();
    }

    public void Apply(RoomInfo room)
    {
        _room = room;
        Guid me = _shell.Me?.Id ?? Guid.Empty;
        Title = room.Name;
        Subtitle = Loc.F("Room.Subtitle", room.Host, room.MapName, room.Region) + (room.HasPassword ? Loc.T("Room.WithPassword") : "");
        MapName = room.MapName;
        MapPlayers = Loc.F("Room.UpTo", GameText.Players(room.MaxPlayers));
        Cash = room.Settings.StartingCash.ToString("N0", System.Globalization.CultureInfo.InvariantCulture).Replace(',', ' ');
        Superweapons = room.Settings.LimitSuperweapons ? Loc.T("Common.Limited") : Loc.T("Common.Unlimited");
        Spectators = GameText.Spectators(room.Settings);
        _showingSettings = true;
        EditCash = room.Settings.StartingCash;
        EditLimitSuperweapons = room.Settings.LimitSuperweapons;
        EditAllowSpectators = room.Settings.AllowSpectators;
        EditSpectatorDelay = room.Settings.SpectatorDelay;
        HasBots = room.Slots.Any(s => s.State == SlotState.Bot);
        EditRated = room.Settings.Rated && !HasBots;
        RatedText = HasBots ? Loc.T("Room.RatedBots") : room.Settings.Rated ? Loc.T("Room.RatedYes") : Loc.T("Room.RatedNo");
        _showingSettings = false;
        if (room.MapId != _pictureMapId)
        {
            _pictureMapId = room.MapId;
            Picture = null;
            ShowMapStatus(() => "");
            ShowMap(room.MapId);
            // A custom map starts downloading as soon as the player is in the room, or the host picked it,
            // so the game need not wait for it; the picture comes after it.
            CanRetryMap = false;
            _ = GetMapAsync(room.MapId);
        }
        ShowMarkers();

        SlotInfo? mine = room.Slots.FirstOrDefault(s => s.UserId == me);
        IsHost = mine?.IsHost == true;

        // The room lists the places of its map; the lobby keeps closed slots up to 32 players. Only
        // the rows of slots that changed are made again: the list stays where it is scrolled.
        List<SlotInfo> shown = room.Slots.Where(s => s.Index < room.MaxPlayers).ToList();
        for (int i = 0; i < shown.Count; ++i)
        {
            SlotInfo slot = shown[i];
            bool slotMine = slot.State == SlotState.Player && slot.UserId == me;
            if (i < Slots.Count && Slots[i].Shows(slot, slotMine, IsHost, room.MaxPlayers))
                continue;
            var row = new SlotRow(slot, slotMine, IsHost, this, room.MaxPlayers);
            if (i < Slots.Count)
                Slots[i] = row;
            else
                Slots.Add(row);
        }
        while (Slots.Count > shown.Count)
            Slots.RemoveAt(Slots.Count - 1);
        PickStartCommand.NotifyCanExecuteChanged();
        ClearStartCommand.NotifyCanExecuteChanged();

        IsGuest = !IsHost;
        AmReady = mine?.Ready == true;
        List<SlotInfo> players = room.Slots.Where(s => s.State is SlotState.Player or SlotState.Bot).ToList();
        bool othersReady = players.Where(p => !p.IsHost).All(p => p.Ready);
        CanStart = IsHost && players.Count >= 2 && othersReady;
        StartHint = !IsHost ? Loc.T("Room.HintGuest")
            : players.Count < 2 ? Loc.T("Room.HintNeedPlayer")
            : othersReady ? Loc.T("Room.HintAllReady") : Loc.T("Room.HintWaiting");
    }

    public void AddChat(ChatMessage message)
    {
        Chat.Add(new ChatLine(message));
        while (Chat.Count > HomeViewModel.MaxChatLines)
            Chat.RemoveAt(0);
    }

    public Task ChangeSlotAsync(SlotChange change) => _shell.RunAsync(async () => Apply(await _shell.Api.ChangeSlotAsync(change)));

    public Task SetBotAsync(int slot, BotDifficulty? difficulty) => _shell.RunAsync(async () => Apply(await _shell.Api.SetBotAsync(slot, difficulty)));

    public Task ChangeBotAsync(int slot, SlotChange change) => _shell.RunAsync(async () => Apply(await _shell.Api.ChangeBotAsync(slot, change)));

    [RelayCommand]
    private Task ToggleReadyAsync() => _shell.RunAsync(async () => Apply(await _shell.Api.SetReadyAsync(!AmReady)));

    [RelayCommand]
    private Task StartAsync() => _shell.RunAsync(async () => await _shell.Api.StartGameAsync());

    [RelayCommand]
    private Task LeaveAsync() => _shell.RunAsync(async () =>
    {
        await _shell.Api.LeaveRoomAsync();
        _shell.ShowGames();
    });

    [RelayCommand]
    private Task SendChatAsync() => _shell.RunAsync(async () =>
    {
        string text = ChatText.Trim();
        if (text.Length == 0)
            return;
        await _shell.Api.SendChatAsync(ChatChannels.ForRoom(Id), text);
        ChatText = "";
    });
}
