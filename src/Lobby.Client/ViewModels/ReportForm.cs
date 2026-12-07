using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lobby.Client.Services;
using Lobby.Contracts;

namespace Lobby.Client.ViewModels;

/// <summary>The sending of a report as the settings, the page of a match after a crash and the window of a crash show it.</summary>
public sealed partial class ReportForm : ObservableObject
{
    private readonly ILobbyApi _api;
    private readonly AppSettings _settings;
    private readonly Func<string?> _gameDirectory;

    public ReportForm(ILobbyApi api, AppSettings settings, Func<string?> gameDirectory)
    {
        _api = api;
        _settings = settings;
        _gameDirectory = gameDirectory;
    }

    /// <summary>What the player wrote of what happened, if anything.</summary>
    [ObservableProperty]
    private string _note = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    private bool _sending;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _status = "";

    public bool HasStatus => Status.Length > 0;

    public int MaxNoteLength => ReportUpload.MaxNoteLength;

    private bool CanSend => !Sending;

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        Sending = true;
        Status = Loc.T("Report.Sending");
        try
        {
            string id = await ProblemReport.SendAsync(_api, _settings, _gameDirectory(), Note);
            Status = Loc.F("Report.Sent", id);
            Note = "";
        }
        catch (LobbyApiException exception)
        {
            Status = Loc.F("Report.Failed", exception.Message);
        }
        finally
        {
            Sending = false;
        }
    }
}
