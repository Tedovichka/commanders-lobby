using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using Lobby.Contracts;

namespace Lobby.Server;

/// <summary>
/// The way of the players to their game servers through this service. Each message of the WebSocket at
/// /play/{match} is a datagram of the game, which goes to the UDP port of the game server on this
/// machine, and each datagram the server sends back goes back as a message. A player then needs only the
/// address of the lobby, which may be behind the proxy or the tunnel of Cloudflare, and the game servers
/// need no ports open to the internet. The game servers see each tunnel as a client of its own address.
/// A game on a game node goes on from here over a WebSocket of the node, which the node opens for each
/// tunnel, to the UDP port of the game server there.
/// </summary>
public sealed class GameTunnel
{
    private readonly MatchManager _matches;
    private readonly NodeRegistry _nodes;
    private readonly ILogger<GameTunnel> _log;

    public GameTunnel(MatchManager matches, NodeRegistry nodes, ILogger<GameTunnel> log)
    {
        _matches = matches;
        _nodes = nodes;
        _log = log;
    }

    public async Task RunAsync(Guid matchId, HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        // The join token of a player in the game: the game server checks it again, this keeps strangers
        // from the UDP ports of this machine.
        TunnelTarget? target = _matches.FindTunnel(matchId, context.Request.Query["token"].ToString());
        if (target is null)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (target.Node is string node)
        {
            await ToNodeAsync(matchId, node, target.Heard, context);
            return;
        }

        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
        using var udp = DirectWay.LoopbackUdp();
        udp.Connect(IPAddress.Loopback, target.Port);
        _log.LogInformation("Tunnel of game {Match} to UDP port {Port} opened", matchId, target.Port);
        await Datagrams.BridgeAsync(socket, udp, context.RequestAborted);
        _log.LogInformation("Tunnel of game {Match} to UDP port {Port} closed", matchId, target.Port);
    }

    private async Task ToNodeAsync(Guid matchId, string node, Action? heard, HttpContext context)
    {
        // The node first: a player whose node does not answer hears so before the WebSocket opens.
        await using NodeTunnel? tunnel = await _nodes.OpenTunnelAsync(node, matchId, context.RequestAborted);
        if (tunnel is null)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }
        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
        _log.LogInformation("Tunnel of game {Match} to node {Node} opened", matchId, node);
        // Each datagram from the node tells the lobby that the game server plays: a node whose link to the lobby broke
        // keeps its game while its tunnels carry it (NodeTunnelGraceSeconds).
        await Datagrams.BridgeAsync(socket, tunnel.Socket, context.RequestAborted, fromSecond: heard);
        _log.LogInformation("Tunnel of game {Match} to node {Node} closed", matchId, node);
    }
}

/// <summary>Where the tunnel of a player goes: a UDP port of this machine, or the game node that runs the game. Heard is
/// called for each datagram that comes from the node.</summary>
public sealed record TunnelTarget(int Port, string? Node = null, Action? Heard = null);

/// <summary>Datagrams of the game as messages of WebSockets, to a UDP port or to another WebSocket.</summary>
public static class Datagrams
{
    /// <summary>The largest datagram of UDP over IPv4, as the game reads them.</summary>
    public const int MaxDatagram = 65507;

    /// <summary>Carries the datagrams of a WebSocket to a UDP socket connected to a game server and back, until one side ends.</summary>
    public static Task BridgeAsync(WebSocket socket, UdpClient udp, CancellationToken stop) =>
        RunBothAsync(socket, null, token => ToUdpAsync(socket, udp, token), token => FromUdpAsync(udp, socket, token), stop);

    /// <summary>Carries the messages of two WebSockets to each other, until one of them ends. fromSecond is called for
    /// each message of the second one.</summary>
    public static Task BridgeAsync(WebSocket first, WebSocket second, CancellationToken stop, Action? fromSecond = null) =>
        RunBothAsync(first, second, token => CopyAsync(first, second, null, token), token => CopyAsync(second, first, fromSecond, token), stop);

    private static async Task RunBothAsync(WebSocket socket, WebSocket? other, Func<CancellationToken, Task> one, Func<CancellationToken, Task> two,
        CancellationToken stop)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(stop);
        Task first = one(both.Token);
        Task second = two(both.Token);
        await Task.WhenAny(first, second);
        both.Cancel();
        try
        {
            await Task.WhenAll(first, second);
        }
        catch (Exception exception) when (exception is OperationCanceledException or WebSocketException or SocketException or ObjectDisposedException)
        {
        }
        await CloseAsync(socket);
        if (other is not null)
            await CloseAsync(other);
    }

    /// <summary>
    /// Closes a WebSocket as WebSockets close. The side that closes first waits for the answer of the other:
    /// a connection that goes before the other side read all of it may lose the last messages, the end of a
    /// broadcast with them.
    /// </summary>
    public static async Task CloseAsync(WebSocket socket)
    {
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
            return;
        try
        {
            using var closing = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if (socket.State == WebSocketState.Open)
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, closing.Token);
            else
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, closing.Token);
        }
        catch (Exception exception) when (exception is OperationCanceledException or WebSocketException or ObjectDisposedException)
        {
        }
    }

    /// <summary>The next datagram of a WebSocket into the buffer: its length, or -1 when the WebSocket closed or
    /// sent something that is no datagram of the game.</summary>
    public static async Task<int> ReceiveAsync(WebSocket socket, byte[] buffer, CancellationToken stop)
    {
        while (true)
        {
            int length = 0;
            ValueWebSocketReceiveResult result;
            do
            {
                if (length == buffer.Length)
                    return -1;   // No datagram is that long: not a game.
                result = await socket.ReceiveAsync(buffer.AsMemory(length), stop);
                if (result.MessageType == WebSocketMessageType.Close)
                    return -1;
                length += result.Count;
            }
            while (!result.EndOfMessage);
            if (result.MessageType == WebSocketMessageType.Binary && length > 0)
                return length;
        }
    }

    private static async Task ToUdpAsync(WebSocket socket, UdpClient udp, CancellationToken stop)
    {
        var buffer = new byte[MaxDatagram];
        int length;
        while ((length = await ReceiveAsync(socket, buffer, stop)) >= 0)
            await udp.SendAsync(buffer.AsMemory(0, length), stop);
    }

    private static async Task FromUdpAsync(UdpClient udp, WebSocket socket, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            UdpReceiveResult datagram;
            try
            {
                datagram = await udp.ReceiveAsync(stop);
            }
            catch (SocketException)
            {
                // The game server is not up yet or went away: the system said so for a datagram that
                // went there. The game decides what that means.
                continue;
            }
            await socket.SendAsync(datagram.Buffer, WebSocketMessageType.Binary, endOfMessage: true, stop);
        }
    }

    private static async Task CopyAsync(WebSocket from, WebSocket to, Action? heard, CancellationToken stop)
    {
        var buffer = new byte[MaxDatagram];
        int length;
        while ((length = await ReceiveAsync(from, buffer, stop)) >= 0)
        {
            heard?.Invoke();
            await to.SendAsync(buffer.AsMemory(0, length), WebSocketMessageType.Binary, endOfMessage: true, stop);
        }
    }
}
