using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lobby.Client.Services;
using Lobby.Contracts;

namespace Lobby.Client.ViewModels;

public sealed partial class RegionChoice : ViewModelBase
{
    public RegionChoice(RegionInfo info, double? ping)
    {
        Info = info;
        Ping = ping;
    }

    public RegionInfo Info { get; }

    public double? Ping { get; }

    public string Name => Info.Name;

    public string PingText => Ping is double ms ? Loc.F("Login.Ping", ms) : Loc.T("Login.NoAnswer");

    [ObservableProperty]
    private bool _isSelected;
}

public sealed partial class LoginViewModel : ViewModelBase
{
    private readonly ShellViewModel _shell;

    public LoginViewModel(ShellViewModel shell)
    {
        _shell = shell;
        _login = shell.Settings.Login ?? "";
        _remember = shell.Settings.Remember;
    }

    [ObservableProperty]
    private string _login;

    [ObservableProperty]
    private string _password = "";

    [ObservableProperty]
    private string _passwordRepeat = "";

    [ObservableProperty]
    private bool _remember;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(SubmitText), nameof(SwitchText), nameof(SwitchAction))]
    private bool _isRegister;

    [ObservableProperty]
    private bool _busy;

    [ObservableProperty]
    private string? _error;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ServerStatus), nameof(ServerProblem))]
    private bool _serverOnline;

    /// <summary>The server answered, or did not, at least once.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ServerStatus), nameof(ServerProblem))]
    private bool _serverChecked;

    /// <summary>The server was checked and is out of reach: the only time the login screen speaks of it.</summary>
    public bool ServerProblem => ServerChecked && !ServerOnline;

    public string ServerStatus => !ServerChecked ? Loc.T("Login.CheckingServer") : ServerOnline ? Loc.T("Login.ServerOnline") : Loc.T("Login.ServerOffline");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GameStatus))]
    private bool _gameFound;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GameStatus))]
    private bool _gameChecked;

    /// <summary>The folder that the player chose has no game for the lobby.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GameStatus))]
    private bool _wrongFolder;

    public string GameStatus => !GameChecked ? Loc.T("Login.SearchingGame")
        : WrongFolder ? Loc.F("Login.NoExe", GameLauncher.ExeName)
        : GameFound ? Loc.T("Login.GameFound") : Loc.T("Login.GameNotFound");

    [ObservableProperty]
    private string? _gameDirectory;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RegionAuto))]
    private bool _regionManual;

    /// <summary>The region with the lowest ping, which the lobby takes unless the player chooses.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BestRegionName), nameof(BestRegionNote))]
    private RegionChoice? _bestRegion;

    public string BestRegionName => BestRegion?.Name ?? "—";

    public string BestRegionNote => BestRegion is null ? ""
        : BestRegion.Ping is double ms ? Loc.F("Login.ChosenByPing", ms) : BestRegion.PingText;

    public bool RegionAuto => !RegionManual;

    /// <summary>In the game window there is no window to close, so the screen offers to close the game.</summary>
    public bool CanQuit => _shell.InGameWindow;

    [RelayCommand]
    private void Quit() => _shell.QuitCommand.Execute(null);

    public IReadOnlyList<LanguageOption> Languages => LanguageOption.All;

    public LanguageOption? Language
    {
        get => LanguageOption.Of(Loc.Instance.Language);
        set
        {
            if (value is not null)
                _shell.SetLanguage(value.Language);
        }
    }

    public ObservableCollection<RegionChoice> Regions { get; } = new();

    public string Title => IsRegister ? Loc.T("Login.TitleRegister") : Loc.T("Login.TitleSignIn");

    public string SubmitText => IsRegister ? Loc.T("Login.SubmitRegister") : Loc.T("Login.SubmitSignIn");

    public string SwitchText => IsRegister ? Loc.T("Login.HaveAccount") : Loc.T("Login.NoAccount");

    public string SwitchAction => IsRegister ? Loc.T("Login.SignIn") : Loc.T("Login.CreateAccount");

    public string Version => Loc.F("Login.Version", typeof(LoginViewModel).Assembly.GetName().Version?.ToString(3) ?? "")
        + (string.IsNullOrWhiteSpace(AppSettings.Profile) ? "" : Loc.F("Login.Profile", AppSettings.Profile));

    /// <summary>Checks the server and the game, and pings the regions.</summary>
    [RelayCommand]
    public async Task RefreshAsync()
    {
        GameDirectory = _shell.Launcher.FindGameDirectory();
        GameFound = GameDirectory is not null;
        WrongFolder = false;
        GameChecked = true;

        ServerOnline = await _shell.Api.IsServerOnlineAsync();
        ServerChecked = true;
        if (!ServerOnline)
            return;

        IReadOnlyList<RegionInfo> regions;
        try
        {
            regions = await _shell.Api.GetRegionsAsync();
        }
        catch (LobbyApiException)
        {
            return;
        }
        double?[] pings = await Task.WhenAll(regions.Select(r => Pinger.PingRegionAsync(r, new Uri(_shell.Settings.ServerUrl))));
        Regions.Clear();
        for (int i = 0; i < regions.Count; ++i)
            Regions.Add(new RegionChoice(regions[i], pings[i]));
        RegionChoice? best = Regions.Where(r => r.Ping is not null).OrderBy(r => r.Ping).FirstOrDefault() ?? Regions.FirstOrDefault();
        RegionChoice? chosen = Regions.FirstOrDefault(r => r.Info.Id == _shell.Settings.Region);
        RegionManual = chosen is not null;
        Select(chosen ?? best);
        if (best is not null)
        {
            BestRegion = best;
        }
    }

    private void Select(RegionChoice? region)
    {
        foreach (RegionChoice choice in Regions)
            choice.IsSelected = choice == region;
        if (region is not null)
            _shell.Region = region.Info.Id;
    }

    [RelayCommand]
    private void ChooseRegion(RegionChoice region)
    {
        RegionManual = true;
        _shell.Settings.Region = region.Info.Id;
        _shell.Settings.Save();
        Select(region);
    }

    [RelayCommand]
    private void ChooseManually() => RegionManual = true;

    [RelayCommand]
    private void UseAutoRegion()
    {
        RegionManual = false;
        _shell.Settings.Region = null;
        _shell.Settings.Save();
        Select(Regions.Where(r => r.Ping is not null).OrderBy(r => r.Ping).FirstOrDefault() ?? Regions.FirstOrDefault());
    }

    [RelayCommand]
    private void SwitchMode()
    {
        IsRegister = !IsRegister;
        Error = null;
    }

    [RelayCommand]
    private async Task BrowseGameAsync()
    {
        if (_shell.PickFolder is null)
            return;
        string? folder = await _shell.PickFolder();
        if (folder is null)
            return;
        if (!GameLauncher.IsGameDirectory(folder))
        {
            WrongFolder = true;
            GameFound = false;
            GameChecked = true;
            return;
        }
        _shell.Settings.GameDirectory = folder;
        _shell.Settings.Save();
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task SubmitAsync()
    {
        Error = null;
        if (IsRegister && Password != PasswordRepeat)
        {
            Error = Loc.T("Login.PasswordsDiffer");
            return;
        }
        Busy = true;
        try
        {
            AuthResponse auth = IsRegister
                ? await _shell.Api.RegisterAsync(Login.Trim(), Password)
                : await _shell.Api.LoginAsync(Login.Trim(), Password, Remember);
            _shell.Settings.Login = auth.User.Login;
            _shell.Settings.Remember = Remember;
            _shell.Settings.SessionToken = Remember ? auth.Token : null;
            _shell.Settings.Save();
            Password = "";
            PasswordRepeat = "";
            await _shell.EnterLobbyAsync(auth.Token);
        }
        catch (LobbyApiException exception)
        {
            Error = exception.Message;
        }
        finally
        {
            Busy = false;
        }
    }
}
