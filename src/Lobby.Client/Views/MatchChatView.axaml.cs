using Avalonia.Controls;
using Avalonia.Threading;

namespace Lobby.Client.Views;

public partial class MatchChatView : UserControl
{
    public MatchChatView()
    {
        InitializeComponent();
        // The player writes at once, like in the game's chat box, and sees the newest lines.
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            this.FindControl<TextBox>("Input")?.Focus();
            this.FindControl<ScrollViewer>("History")?.ScrollToEnd();
        }, DispatcherPriority.Loaded);
    }
}
