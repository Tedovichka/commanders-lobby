using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lobby.Client.Services;
using Lobby.Contracts;

namespace Lobby.Client.ViewModels;

/// <summary>Who reads a line of the chat of a match.</summary>
public enum MatchChatAudience
{
    Everyone,
    Allies,
    Spectators,
}

public sealed record MatchChatLine(string From, string Text, MatchChatAudience Audience, string Color)
{
    public IBrush Brush => Avalonia.Media.Brush.Parse(Color);

    /// <summary>The mark of a line that not everybody reads.</summary>
    public string Prefix => Audience switch
    {
        MatchChatAudience.Allies => Loc.T("MatchChat.ToAllies"),
        MatchChatAudience.Spectators => Loc.T("MatchChat.ToSpectators"),
        _ => "",
    };
}

/// <summary>
/// The chat of a running match in place of the game's chat box: the lines so far and a line to
/// write, to everybody or to the allies. Sending goes back to the game, like in the game; beside the
/// menu of the match or the page of a pause, the page stays. Spectators write to spectators only.
/// </summary>
public sealed partial class MatchChatViewModel : ViewModelBase, IDisposable
{
    private readonly ShellViewModel _shell;
    private readonly Guid _matchId;
    private readonly bool _backToGame;

    public MatchChatViewModel(ShellViewModel shell, Guid matchId, bool spectator, bool toAllies, ObservableCollection<MatchChatLine> lines, bool backToGame = true)
    {
        _shell = shell;
        _matchId = matchId;
        _backToGame = backToGame;
        IsSpectator = spectator;
        _toAllies = toAllies && !spectator;
        Lines = lines;
        Lines.CollectionChanged += OnLinesChanged;
    }

    private void OnLinesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => OnPropertyChanged(nameof(HasNoLines));

    public void Dispose() => Lines.CollectionChanged -= OnLinesChanged;

    public ObservableCollection<MatchChatLine> Lines { get; }

    public bool IsSpectator { get; }

    public bool IsPlayer => !IsSpectator;

    public bool HasNoLines => Lines.Count == 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToEveryone), nameof(Audience), nameof(Placeholder))]
    private bool _toAllies;

    public bool ToEveryone
    {
        get => !ToAllies;
        set => ToAllies = !value;
    }

    public string Audience => IsSpectator ? Loc.T("MatchChat.Spectators") : ToAllies ? Loc.T("MatchChat.Allies") : Loc.T("MatchChat.Everyone");

    public string Placeholder => Loc.F("MatchChat.Placeholder", Audience);

    [ObservableProperty]
    private string _text = "";

    [RelayCommand]
    private Task SendAsync() => _shell.RunAsync(async () =>
    {
        string text = Text.Trim();
        if (text.Length > 0)
            await _shell.Api.SendChatAsync(ToAllies ? ChatChannels.ForTeam(_matchId) : ChatChannels.ForMatch(_matchId), text);
        Text = "";
        if (_backToGame)
            _shell.CloseOverlay();
    });

    [RelayCommand]
    private void Back() => _shell.CloseOverlay();
}
