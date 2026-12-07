using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lobby.Client.Services;

namespace Lobby.Client.ViewModels;

/// <summary>
/// The window of the first start on Linux without Zero Hour from Steam: Proton, which the client downloads
/// once, or the Wine of the system. It sets up the choice and keeps it; the client then starts again,
/// into the game window.
/// </summary>
public sealed partial class RunnerSetupViewModel : ViewModelBase
{
    private readonly string _gameDirectory;
    private readonly AppSettings _settings;
    private readonly RunnerProbe _probe;
    private CancellationTokenSource? _cancel;

    public RunnerSetupViewModel(string gameDirectory, AppSettings settings, RunnerProbe probe)
    {
        _gameDirectory = gameDirectory;
        _settings = settings;
        _probe = probe;
        long download = LinuxRunner.ProtonDownloadBytes(probe);
        ProtonText = !probe.ProtonPossible ? Loc.T("Runner.NeedsPython")
            : download > 0 ? Loc.F("Runner.ProtonDownload", LinuxRunner.Megabytes(download))
            : Loc.T("Runner.Ready");
        WineText = probe.Wine is null ? Loc.T("Runner.NoWine") : Loc.F("Runner.WineHave", probe.Wine);
    }

    /// <summary>The choice is set up and kept: the client starts again with it.</summary>
    public bool Done { get; private set; }

    public event Action? Finished;

    public string ProtonText { get; }

    public string WineText { get; }

    public bool CanUseProton => _probe.ProtonPossible && !Busy;

    public bool CanUseWine => _probe.Wine is not null && !Busy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUseProton), nameof(CanUseWine), nameof(ShowChoice))]
    [NotifyCanExecuteChangedFor(nameof(UseProtonCommand), nameof(UseWineCommand))]
    private bool _busy;

    public bool ShowChoice => !Busy;

    [ObservableProperty]
    private string _stepText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Percent))]
    private bool _stepUnknown = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Percent))]
    private double _fraction;

    public double Percent => Fraction * 100;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _error = "";

    public bool HasError => Error.Length > 0;

    [RelayCommand(CanExecute = nameof(CanUseProton))]
    private Task UseProtonAsync() => SetUpAsync(LinuxRunner.Proton);

    [RelayCommand(CanExecute = nameof(CanUseWine))]
    private Task UseWineAsync() => SetUpAsync(LinuxRunner.Wine);

    private async Task SetUpAsync(string choice)
    {
        Error = "";
        Busy = true;
        _cancel = new CancellationTokenSource();
        var progress = new Progress<RunnerStep>(step =>
        {
            StepText = step.Text;
            StepUnknown = step.Fraction is null;
            Fraction = step.Fraction ?? 0;
        });
        try
        {
            await Task.Run(() => LinuxRunner.SetUpAsync(_gameDirectory, choice, _probe, progress, _cancel.Token));
            _settings.LinuxRunner = choice;
            _settings.Save();
            ClientLog.Write("The game runs with " + choice);
            Done = true;
            Finished?.Invoke();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is IOException or HttpRequestException or InvalidDataException
            or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            ClientLog.Write($"Setting up {choice} failed: {exception.Message}");
            Error = Loc.F("Runner.Failed", exception.Message);
        }
        finally
        {
            _cancel.Dispose();
            _cancel = null;
            Busy = false;
        }
    }

    [RelayCommand]
    private void Cancel() => _cancel?.Cancel();

    [RelayCommand]
    private void Quit() => Finished?.Invoke();
}
