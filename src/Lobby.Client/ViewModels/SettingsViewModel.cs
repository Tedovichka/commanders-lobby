using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lobby.Client.Services;

namespace Lobby.Client.ViewModels;

/// <summary>A language of the client, by its own name.</summary>
public sealed record LanguageOption(UiLanguage Language, string Name)
{
    public static IReadOnlyList<LanguageOption> All { get; } = new[]
    {
        new LanguageOption(UiLanguage.English, "English"),
    };

    public static LanguageOption Of(UiLanguage language) => All.First(option => option.Language == language);
}

/// <summary>One choice of a setting: the value the game or the lobby keeps, and how it reads.</summary>
public sealed record SettingChoice(int Value, string Name);

/// <summary>
/// A setting on the settings page. Most are the game's, by their keys in its Options.ini; the game
/// sends what it uses and applies what changes. Some the lobby keeps itself.
/// </summary>
public abstract partial class SettingItem : ObservableObject
{
    private readonly string _label;
    private readonly string? _note;
    private bool _loading;

    protected SettingItem(string key, string label, string? note)
    {
        Key = key;
        _label = label;
        _note = note;
    }

    /// <summary>The key in the messages to the game; empty for what only the lobby keeps.</summary>
    public string Key { get; }

    public string Label => Loc.T(_label);

    public string Note => _note is null ? "" : Loc.T(_note);

    public bool HasNote => _note is not null;

    /// <summary>The details of the picture can be changed only with the custom detail level, as in the game.</summary>
    [ObservableProperty]
    private bool _isEnabled = true;

    public abstract int Value { get; }

    /// <summary>Called when the player changed it, not when the game sent it.</summary>
    public Action<SettingItem>? Changed { get; set; }

    /// <summary>Takes the value the game uses, without sending it back.</summary>
    public void Load(int value) => Quietly(() => Show(value));

    protected abstract void Show(int value);

    /// <summary>Changes that the player did not make: nobody hears of them.</summary>
    protected void Quietly(Action change)
    {
        _loading = true;
        try
        {
            change();
        }
        finally
        {
            _loading = false;
        }
    }

    protected void Report()
    {
        if (!_loading)
            Changed?.Invoke(this);
    }

    public virtual void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(Note));
    }
}

public sealed partial class ToggleSetting : SettingItem
{
    public ToggleSetting(string key, string label, bool on, string? note = null) : base(key, label, note)
    {
        _on = on;
    }

    [ObservableProperty]
    private bool _on;

    partial void OnOnChanged(bool value) => Report();

    public override int Value => On ? 1 : 0;

    protected override void Show(int value) => On = value != 0;
}

public sealed partial class SliderSetting : SettingItem
{
    public SliderSetting(string key, string label, double minimum, double maximum, double step, double value, string? note = null) : base(key, label, note)
    {
        Minimum = minimum;
        Maximum = maximum;
        Step = step;
        _number = value;
    }

    public double Minimum { get; }
    public double Maximum { get; }
    public double Step { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Display))]
    private double _number;

    public string Display => Math.Round(Number).ToString(CultureInfo.InvariantCulture);

    partial void OnNumberChanged(double value) => Report();

    public override int Value => (int)Math.Round(Number);

    protected override void Show(int value) => Number = value;
}

public sealed partial class ChoiceSetting : SettingItem
{
    private readonly Func<IReadOnlyList<SettingChoice>> _options;

    public ChoiceSetting(string key, string label, Func<IReadOnlyList<SettingChoice>> options, int value, string? note = null) : base(key, label, note)
    {
        _options = options;
        Options = options();
        _selected = Nearest(value);
    }

    public IReadOnlyList<SettingChoice> Options { get; private set; }

    [ObservableProperty]
    private SettingChoice? _selected;

    partial void OnSelectedChanged(SettingChoice? value)
    {
        if (value is not null)
            Report();
    }

    public override int Value => Selected?.Value ?? 0;

    protected override void Show(int value) => Selected = Nearest(value);

    /// <summary>The choice of the value, or the closest one for a value the list does not have.</summary>
    private SettingChoice Nearest(int value) => Options.FirstOrDefault(o => o.Value == value) ?? Options.MinBy(o => Math.Abs(o.Value - value))!;

    /// <summary>The names of the choices in the new language.</summary>
    public override void OnLanguageChanged()
    {
        base.OnLanguageChanged();
        int value = Value;
        Quietly(() =>
        {
            Options = _options();
            OnPropertyChanged(nameof(Options));
            Selected = Nearest(value);
        });
    }
}

/// <summary>A button among the settings, like opening the game window again.</summary>
public sealed class ActionSetting : SettingItem
{
    public ActionSetting(string label, IRelayCommand command, string? note = null) : base("", label, note)
    {
        Command = command;
    }

    public IRelayCommand Command { get; }

    public override int Value => 0;

    protected override void Show(int value)
    {
    }
}

/// <summary>A report of a problem with what the player writes of it, see ProblemReport.</summary>
public sealed class ReportSetting : SettingItem
{
    public ReportSetting(ReportForm form) : base("", "Report.Question", "Report.Note")
    {
        Form = form;
    }

    public ReportForm Form { get; }

    public override int Value => 0;

    protected override void Show(int value)
    {
    }
}

/// <summary>A part of the settings page, in two columns.</summary>
public sealed partial class SettingsSection : ObservableObject
{
    private readonly string _title;

    public SettingsSection(string title, IReadOnlyList<SettingItem> left, IReadOnlyList<SettingItem> right)
    {
        _title = title;
        Left = left;
        Right = right;
    }

    public string Title => Loc.T(_title);

    public IReadOnlyList<SettingItem> Left { get; }

    public IReadOnlyList<SettingItem> Right { get; }

    public IEnumerable<SettingItem> Items => Left.Concat(Right);

    /// <summary>The section the page shows.</summary>
    [ObservableProperty]
    private bool _isActive;

    public void OnLanguageChanged() => OnPropertyChanged(nameof(Title));
}

/// <summary>
/// The settings of the game, which the lobby shows in place of the game's options menu. Every change
/// goes to the game at once, which applies it like its options menu and saves it in Options.ini.
/// The size of the window, the height of the camera, the smooth motion and the frame limit of a match
/// the lobby keeps itself.
/// </summary>
public sealed partial class SettingsViewModel : ViewModelBase
{
    private const int CustomDetail = 4;

    private readonly ShellViewModel _shell;
    private readonly DispatcherTimer _apply;
    private readonly ChoiceSetting _detail;
    private readonly ChoiceSetting _resolution;
    private readonly ToggleSetting _fullScreen;
    private readonly ChoiceSetting _cameraHeight;
    private readonly ToggleSetting _smoothMotion;
    private readonly ChoiceSetting _matchFps;
    private readonly IReadOnlyList<DisplayMode> _modes;
    private readonly List<SettingItem> _details = new();

    public SettingsViewModel(ShellViewModel shell, IReadOnlyDictionary<string, int> current, bool overMatch)
    {
        _shell = shell;
        OverMatch = overMatch;
        int Get(string key, int fallback) => current.TryGetValue(key, out int value) ? value : fallback;
        T Game<T>(T item) where T : SettingItem
        {
            item.Changed = OnGameSettingChanged;
            return item;
        }
        ToggleSetting Flag(string key, string label, int fallback) => Game(new ToggleSetting(key, label, Get(key, fallback) != 0));
        ToggleSetting Detail(string key, string label, int fallback)
        {
            ToggleSetting item = Flag(key, label, fallback);
            _details.Add(item);
            return item;
        }
        SliderSetting Slider(string key, string label, double min, double max, double step, int fallback) =>
            Game(new SliderSetting(key, label, min, max, step, Get(key, fallback)));
        ChoiceSetting Choice(string key, string label, Func<IReadOnlyList<SettingChoice>> options, int fallback, string? note = null) =>
            Game(new ChoiceSetting(key, label, options, Get(key, fallback), note));
        static Func<IReadOnlyList<SettingChoice>> Choices(params (int Value, string Key)[] choices) =>
            () => choices.Select(c => new SettingChoice(c.Value, Loc.T(c.Key))).ToList();
        Func<IReadOnlyList<SettingChoice>> hudText = Choices((0, "Settings.Off"), (8, "Settings.Small"), (10, "Settings.Medium"), (12, "Settings.Large"), (16, "Settings.Huge"));

        var sound = new SettingsSection("Settings.Sound",
            new SettingItem[]
            {
                Slider("MusicVolume", "Settings.Music", 0, 100, 1, 50),
                Slider("SFXVolume", "Settings.Effects", 0, 100, 1, 70),
                Slider("VoiceVolume", "Settings.Voices", 0, 100, 1, 70),
            },
            new SettingItem[]
            {
                Slider("MoneyTransactionVolume", "Settings.MoneySound", 0, 100, 1, 50),
            });

        // The detail level first: the details after it follow it.
        _detail = Choice("StaticGameLOD", "Settings.Detail",
            Choices((0, "Settings.Low"), (1, "Settings.Medium"), (2, "Settings.High"), (3, "Settings.VeryHigh"), (CustomDetail, "Settings.Custom")), 2, "Settings.DetailNote");
        ChoiceSetting textures = Choice("TextureReduction", "Settings.Textures", Choices((0, "Settings.High"), (1, "Settings.Medium"), (2, "Settings.Low")), 0);
        _details.Add(textures);
        SliderSetting particles = Slider("MaxParticleCount", "Settings.Particles", 100, 5000, 100, 3000);
        _details.Add(particles);
        var picture = new SettingsSection("Settings.Picture",
            new SettingItem[]
            {
                _detail,
                Slider("Gamma", "Settings.Brightness", 0, 100, 1, 50),
                textures,
                particles,
                Choice("AntiAliasing", "Settings.AntiAliasing", Choices((0, "Settings.Off"), (2, "Settings.X2"), (4, "Settings.X4"), (8, "Settings.X8")), 0),
                Choice("TextureFilter", "Settings.TextureFilter",
                    Choices((1, "Settings.FilterPoint"), (2, "Settings.FilterBilinear"), (3, "Settings.FilterTrilinear"), (4, "Settings.FilterAnisotropic")), 2),
                Choice("AnisotropyLevel", "Settings.Anisotropy", Choices((2, "Settings.X2"), (4, "Settings.X4"), (8, "Settings.X8"), (16, "Settings.X16")), 2,
                    "Settings.AfterRestart"),
            },
            new SettingItem[]
            {
                Detail("UseShadowVolumes", "Settings.Shadows3D", 1),
                Detail("UseShadowDecals", "Settings.Shadows2D", 1),
                Detail("UseCloudMap", "Settings.CloudShadows", 1),
                Detail("UseLightMap", "Settings.GroundLighting", 1),
                Detail("ShowSoftWaterEdge", "Settings.SmoothWater", 1),
                Detail("ExtraAnimations", "Settings.ExtraAnimations", 1),
                Detail("HeatEffects", "Settings.HeatEffects", 1),
                Detail("BuildingOcclusion", "Settings.BehindBuildings", 1),
                Detail("ShowTrees", "Settings.Trees", 1),
                Detail("DynamicLOD", "Settings.DynamicLod", 1),
            });

        var controls = new SettingsSection("Settings.Controls",
            new SettingItem[]
            {
                Slider("ScrollFactor", "Settings.ScrollSpeed", 1, 200, 1, 50),
                Flag("UseAlternateMouse", "Settings.AlternateMouse", 0),
                Flag("UseRightMouseScrollWithAlternateMouse", "Settings.RightScroll", 0),
                Flag("UseDoubleClickAttackMove", "Settings.DoubleClickAttackMove", 0),
                Flag("Retaliation", "Settings.Retaliation", 1),
            },
            new SettingItem[]
            {
                Flag("DrawScrollAnchor", "Settings.DrawAnchor", 1),
                Flag("MoveScrollAnchor", "Settings.MoveAnchor", 0),
                Flag("ScreenEdgeScrollEnabledInWindowedApp", "Settings.EdgeScrollWindow", 0),
                Flag("ScreenEdgeScrollEnabledInFullscreenApp", "Settings.EdgeScrollFull", 1),
                Flag("CursorCaptureWindowed", "Settings.CaptureWindow", 1),
                Flag("CursorCaptureFullscreen", "Settings.CaptureFull", 1),
            });

        var interfaceSection = new SettingsSection("Settings.Interface",
            new SettingItem[]
            {
                Choice("RenderFpsFontSize", "Settings.FpsCounter", hudText, 8),
                Choice("SystemTimeFontSize", "Settings.Clock", hudText, 8),
                Choice("GameTimeFontSize", "Settings.GameTime", hudText, 8),
            },
            new SettingItem[]
            {
                Choice("PlayerInfoListFontSize", "Settings.PlayerList", hudText, 8, "Settings.PlayerListNote"),
                Flag("ShowMoneyPerMinute", "Settings.MoneyPerMinute", 0),
                Flag("LanguageFilter", "Settings.LanguageFilter", 1),
            });

        // The window, the camera and the motion, which the lobby keeps.
        DisplayMode resolution = DisplayMode.Parse(shell.Settings.Resolution);
        _modes = DisplayMode.Common.Contains(resolution) ? DisplayMode.Common : DisplayMode.Common.Append(resolution).ToList();
        IReadOnlyList<DisplayMode> modes = _modes;
        _resolution = new ChoiceSetting("", "Settings.Resolution", () => modes.Select((m, i) => new SettingChoice(i, m.Name)).ToList(),
            modes.ToList().IndexOf(resolution), "Settings.WindowNote") { Changed = _ => SaveLobbySettings() };
        _fullScreen = new ToggleSetting("", "Settings.FullScreen", shell.Settings.FullScreen) { Changed = _ => SaveLobbySettings() };
        _cameraHeight = new ChoiceSetting("CameraHeight", "Settings.Camera",
            () => new[] { 100, 150, 200, 250, 300 }.Select(p => new SettingChoice(p, p == 100 ? Loc.T("Settings.CameraOriginal") : $"{p}%")).ToList(),
            shell.Settings.CameraHeight, "Settings.CameraNote") { Changed = _ => LobbySettingChanged() };
        _matchFps = new ChoiceSetting("MatchFps", "Settings.MatchFps",
            () => new[] { 60, 120, 144, 165, 240, 0 }.Select(f => new SettingChoice(f, f == 0 ? Loc.T("Settings.NoLimit") : f.ToString(CultureInfo.InvariantCulture))).ToList(),
            shell.Settings.MatchFps, "Settings.MatchFpsNote") { Changed = _ => LobbySettingChanged() };
        _smoothMotion = new ToggleSetting("SmoothMotion", "Settings.SmoothMotion", shell.Settings.SmoothMotion, "Settings.SmoothMotionNote")
        { Changed = _ => LobbySettingChanged() };
        var window = new SettingsSection("Settings.WindowAndCamera",
            new SettingItem[]
            {
                _resolution,
                _fullScreen,
                new ActionSetting("Settings.Restart", RestartCommand),
            },
            new SettingItem[]
            {
                _cameraHeight,
                _matchFps,
                _smoothMotion,
            });

        var report = new SettingsSection("Settings.Report",
            new SettingItem[] { new ReportSetting(new ReportForm(shell.Api, shell.Settings, shell.Launcher.FindGameDirectory)) },
            Array.Empty<SettingItem>());

        Sections = new[] { sound, picture, controls, interfaceSection, window, report };
        _section = Sections[0];
        _section.IsActive = true;
        ShowDetailLock();
        // A slider sends many values while it moves. The game gets the last one.
        _apply = new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Background, (_, _) => Apply());
    }

    /// <summary>Opened from the running match: closing it goes back to the game.</summary>
    public bool OverMatch { get; }

    public IReadOnlyList<SettingsSection> Sections { get; }

    [ObservableProperty]
    private SettingsSection _section;

    partial void OnSectionChanged(SettingsSection? oldValue, SettingsSection newValue)
    {
        if (oldValue is not null)
            oldValue.IsActive = false;
        newValue.IsActive = true;
    }

    public string BackText => OverMatch ? Loc.T("Common.BackToGame") : Loc.T("Settings.BackHome");

    /// <summary>The window of the game opens again, unless a game runs in it.</summary>
    public bool CanRestart => !OverMatch && _shell.CanRestartGameWindow;

    [RelayCommand]
    private void ShowSection(SettingsSection section) => Section = section;

    public override void OnLanguageChanged()
    {
        foreach (SettingsSection section in Sections)
        {
            section.OnLanguageChanged();
            foreach (SettingItem item in section.Items)
                item.OnLanguageChanged();
        }
        OnPropertyChanged(nameof(BackText));
        base.OnLanguageChanged();
    }

    /// <summary>What the game uses now, after a change: a detail level sets the details.</summary>
    public void Load(IReadOnlyDictionary<string, int> current)
    {
        foreach (SettingsSection section in Sections)
        {
            foreach (SettingItem item in section.Items)
            {
                if (item.Key.Length > 0 && current.TryGetValue(item.Key, out int value) && value != item.Value)
                    item.Load(value);
            }
        }
        ShowDetailLock();
    }

    private void ShowDetailLock()
    {
        bool custom = _detail.Value == CustomDetail;
        foreach (SettingItem item in _details)
            item.IsEnabled = custom;
    }

    private void OnGameSettingChanged(SettingItem item)
    {
        if (item == _detail)
            ShowDetailLock();
        Changed();
    }

    private void LobbySettingChanged()
    {
        SaveLobbySettings();
        // The game takes these at once too, also during a game.
        Changed();
    }

    /// <summary>These belong to the lobby, which starts the game with them.</summary>
    private void SaveLobbySettings()
    {
        _shell.Settings.Resolution = _modes[Math.Clamp(_resolution.Value, 0, _modes.Count - 1)].ToString();
        _shell.Settings.FullScreen = _fullScreen.On;
        _shell.Settings.CameraHeight = _cameraHeight.Value;
        _shell.Settings.SmoothMotion = _smoothMotion.On;
        _shell.Settings.MatchFps = _matchFps.Value;
        _shell.Settings.Save();
    }

    [RelayCommand(CanExecute = nameof(CanRestart))]
    private void Restart()
    {
        Apply();
        SaveLobbySettings();
        _shell.RestartGameWindow();
    }

    private void Changed()
    {
        _apply.Stop();
        _apply.Start();
    }

    private void Apply()
    {
        if (!_apply.IsEnabled)
            return;
        _apply.Stop();
        // In the order of the page: the detail level comes before the details it sets.
        var settings = new Dictionary<string, int>();
        foreach (SettingsSection section in Sections)
        {
            foreach (SettingItem item in section.Items)
            {
                if (item.Key.Length > 0)
                    settings[item.Key] = item.Value;
            }
        }
        _shell.Launcher.Frontend?.ApplySettings(settings);
    }

    [RelayCommand]
    private void Back()
    {
        Apply();
        if (OverMatch)
            _shell.CloseOverlay();
        else
            _shell.ShowGames();
    }
}
