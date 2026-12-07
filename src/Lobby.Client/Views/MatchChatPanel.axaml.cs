using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Threading;
using Lobby.Client.ViewModels;

namespace Lobby.Client.Views;

public partial class MatchChatPanel : UserControl
{
    private MatchChatViewModel? _chat;

    public MatchChatPanel()
    {
        InitializeComponent();
        // The player writes at once and sees the newest lines, also those that come while the page is open.
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            this.FindControl<TextBox>("Input")?.Focus();
            ScrollToEnd();
        }, DispatcherPriority.Loaded);
        DataContextChanged += (_, _) =>
        {
            if (_chat is not null)
                _chat.Lines.CollectionChanged -= OnLinesChanged;
            _chat = DataContext as MatchChatViewModel;
            if (_chat is not null)
                _chat.Lines.CollectionChanged += OnLinesChanged;
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (_chat is not null)
                _chat.Lines.CollectionChanged -= OnLinesChanged;
            _chat = null;
        };
    }

    private void OnLinesChanged(object? sender, NotifyCollectionChangedEventArgs e) => Dispatcher.UIThread.Post(ScrollToEnd, DispatcherPriority.Loaded);

    private void ScrollToEnd() => this.FindControl<ScrollViewer>("History")?.ScrollToEnd();
}
