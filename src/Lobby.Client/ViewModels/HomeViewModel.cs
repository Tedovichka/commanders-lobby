using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lobby.Client.Services;
using Lobby.Contracts;

namespace Lobby.Client.ViewModels;

public sealed class ChatLine
{
    public ChatLine(ChatMessage message)
    {
        From = message.From + ":";
        Text = message.Text;
        Time = message.At.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
    }

    public string From { get; }

    public string Text { get; }

    public string Time { get; }
}

/// <summary>The main screen: the way to the games, who is online, the global chat, and a game to return to.</summary>
public sealed partial class HomeViewModel : ViewModelBase
{
    public const int MaxChatLines = 200;

    private readonly ShellViewModel _shell;

    public HomeViewModel(ShellViewModel shell)
    {
        _shell = shell;
    }

    public ObservableCollection<string> Online { get; } = new();

    public ObservableCollection<ChatLine> Chat { get; } = new();

    [ObservableProperty]
    private string _chatText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveGame))]
    private GameTicket? _activeGame;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RoomsText))]
    private int _openRooms;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MatchesText))]
    private int _runningMatches;

    public string RoomsText => OpenRooms == 0 ? Loc.T("Games.NoRooms") : Loc.F("Home.Rooms", OpenRooms);

    public string MatchesText => RunningMatches == 0 ? Loc.T("Games.NobodyPlays") : Loc.F("Home.Matches", RunningMatches);

    public bool HasActiveGame => ActiveGame is not null;

    public void Apply(LobbyState state)
    {
        ActiveGame = state.ActiveGame;
        SetOnline(state.Online);
    }

    public void SetOnline(IReadOnlyList<string> online)
    {
        Online.Clear();
        foreach (string login in online)
            Online.Add(login);
    }

    public void SetCounts(int rooms, int matches)
    {
        OpenRooms = rooms;
        RunningMatches = matches;
    }

    public void AddChat(ChatMessage message)
    {
        Chat.Add(new ChatLine(message));
        while (Chat.Count > MaxChatLines)
            Chat.RemoveAt(0);
    }

    [RelayCommand]
    private Task SendChatAsync() => _shell.RunAsync(async () =>
    {
        string text = ChatText.Trim();
        if (text.Length == 0)
            return;
        await _shell.Api.SendChatAsync(ChatChannels.Global, text);
        ChatText = "";
    });

    [RelayCommand]
    private void OpenGames() => _shell.ShowGames();

    [RelayCommand]
    private Task RejoinAsync() => _shell.RunAsync(async () =>
    {
        GameTicket ticket = await _shell.Api.RejoinAsync();
        _shell.StartGame(ticket, null);
    });
}
