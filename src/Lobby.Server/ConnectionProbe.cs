using System.Net.WebSockets;

namespace Lobby.Server;

/// <summary>
/// The WebSocket that a page in a room opens to see that the connection of its game gets through: the same way
/// as the tunnel of a match (LobbyRoutes.GameTunnel), through the proxy in front of this service. It sends back
/// the few small messages the page sends, whose round trips the page measures, and closes.
/// </summary>
public static class ConnectionProbe
{
    private const int MaxMessages = 8;
    private const int MaxBytes = 64;

    public static async Task RunAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var buffer = new byte[MaxBytes];
        try
        {
            for (int i = 0; i < MaxMessages; i++)
            {
                WebSocketReceiveResult received = await socket.ReceiveAsync(buffer, timeout.Token);
                if (received.MessageType == WebSocketMessageType.Close || !received.EndOfMessage)
                    break;
                await socket.SendAsync(buffer.AsMemory(0, received.Count), received.MessageType, true, timeout.Token);
            }
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token);
        }
        catch (Exception exception) when (exception is OperationCanceledException or WebSocketException)
        {
            // A page that went away or took too long: nothing to tell it.
        }
    }
}
