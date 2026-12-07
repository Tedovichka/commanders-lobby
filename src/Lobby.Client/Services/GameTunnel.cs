using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Lobby.Contracts;

namespace Lobby.Client.Services;

/// <summary>
/// The way of the game to its game server through the lobby. The game sends its UDP to a port of this
/// client on the loopback address; the client carries each datagram as a message over a WebSocket to the
/// lobby, which hands it to the game server, and the answers come back the same way. So a player needs
/// only the address of the lobby, also behind the proxy or the tunnel of Cloudflare. A broken WebSocket
/// connects again; the game takes the datagrams lost meanwhile as any other lost ones.
/// </summary>
public sealed class GameTunnel : IDisposable
{
    private readonly UdpClient _udp;
    private readonly Uri _url;
    private readonly Uri? _direct;
    private readonly string _directCertificate;
    private readonly CancellationTokenSource _stop = new();
    private volatile IPEndPoint? _game;
    private volatile ClientWebSocket? _socket;

    /// <param name="directUrl">The direct way of the lobby past its proxy, tried first, or empty (DirectWay).</param>
    /// <param name="directCertificate">The hash of the certificate of the direct way.</param>
    public GameTunnel(Uri lobby, Guid matchId, string token, string directUrl = "", string directCertificate = "")
    {
        _udp = DirectWay.LoopbackUdp();
        Port = ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;
        var url = new UriBuilder(new Uri(lobby, LobbyRoutes.GameTunnelUrl(matchId, token)))
        {
            Scheme = lobby.Scheme == Uri.UriSchemeHttps ? "wss" : "ws",
        };
        // A port of its own also needs a port in the URL, also when it is the usual one of wss.
        url.Port = lobby.IsDefaultPort ? -1 : lobby.Port;
        _url = url.Uri;
        if (directUrl.Length > 0 && directCertificate.Length > 0)
        {
            _direct = DirectWay.Url(directUrl, _url);
            _directCertificate = directCertificate;
        }
        else
        {
            _directCertificate = "";
        }
        _ = Task.Run(FromGameAsync);
        _ = Task.Run(ConnectAsync);
    }

    /// <summary>The port of the loopback address that the game sends its UDP to.</summary>
    public int Port { get; }

    public void Dispose()
    {
        _stop.Cancel();
        _socket?.Abort();
        _udp.Dispose();
    }

    /// <summary>A connection that has not opened by then is given up and made again: one may hang on the way.</summary>
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(8);

    /// <summary>
    /// A connection on which nothing comes for so long while the game keeps sending is dead, though neither
    /// side said so: a stall on the way, as to Cloudflare, ended only when the keep-alive of 20 seconds gave
    /// up, and the match waited for the player all that time. The game server answers every frame, paused or
    /// not, so a new connection takes its place at once. A game that sends nothing itself, as one that loads,
    /// gets nothing either, and its connection stays.
    /// </summary>
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(3);

    // When the game last sent a datagram, in Environment.TickCount64.
    private long _lastFromGame;

    private async Task ConnectAsync()
    {
        TimeSpan wait = TimeSpan.FromSeconds(1);
        int attempt = 0;
        while (!_stop.IsCancellationRequested)
        {
            ++attempt;
            ClientWebSocket? direct = _direct is null ? null : await ConnectDirectAsync(attempt);
            using var socket = direct ?? new ClientWebSocket();
            using var connecting = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            connecting.CancelAfter(ConnectTimeout);
            try
            {
                // The direct one is open already, with its options: those of an open WebSocket cannot change.
                if (direct is null)
                {
                    socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                    await socket.ConnectAsync(_url, connecting.Token);
                    ClientLog.Write(attempt == 1 ? "The game reaches its server through the lobby"
                        : $"The game reaches its server through the lobby, at attempt {attempt}");
                }
                wait = TimeSpan.FromSeconds(1);
                _socket = socket;
                if (await ToGameAsync(socket))
                {
                    ClientLog.Write($"Nothing came through the lobby for {Silence.TotalSeconds:0} seconds, the game connects again");
                    wait = TimeSpan.Zero;
                }
            }
            catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
            {
                ClientLog.Write($"The way of the game through the lobby did not open in {ConnectTimeout.TotalSeconds:0} seconds, attempt {attempt}");
                wait = TimeSpan.Zero;
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                // Every other failure is told too: a silent one left a match without its server.
                ClientLog.Write($"The way of the game through the lobby broke, attempt {attempt}: {exception.GetType().Name}: {exception.Message}");
            }
            finally
            {
                _socket = null;
            }
            try
            {
                if (wait > TimeSpan.Zero)
                    await Task.Delay(wait, _stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            wait = TimeSpan.FromSeconds(Math.Clamp(wait.TotalSeconds * 2, 1, 5));
        }
    }

    /// <summary>The direct way of the lobby, past its proxy, or null when it does not open in time.</summary>
    private async Task<ClientWebSocket?> ConnectDirectAsync(int attempt)
    {
        var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        socket.Options.RemoteCertificateValidationCallback = DirectWay.Pin(_directCertificate);
        using var connecting = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        connecting.CancelAfter(DirectWay.ConnectTimeout);
        try
        {
            await socket.ConnectAsync(_direct!, connecting.Token);
            ClientLog.Write(attempt == 1 ? $"The game reaches its server the direct way, {_direct!.Host}:{_direct.Port}"
                : $"The game reaches its server the direct way, {_direct!.Host}:{_direct.Port}, at attempt {attempt}");
            return socket;
        }
        catch (Exception exception) when (!_stop.IsCancellationRequested && exception is WebSocketException or OperationCanceledException
            or IOException or System.Security.Authentication.AuthenticationException)
        {
            ClientLog.Write($"The direct way of the lobby did not open, the game goes through the lobby: {exception.GetType().Name}: {exception.Message}");
            socket.Dispose();
            return null;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Carries the datagrams of the lobby to the game until the connection ends; true if it fell silent.</summary>
    private async Task<bool> ToGameAsync(ClientWebSocket socket)
    {
        var buffer = new byte[65507];
        bool heard = false;
        while (!_stop.IsCancellationRequested)
        {
            int length = 0;
            ValueWebSocketReceiveResult result;
            do
            {
                if (length == buffer.Length)
                    return false;
                Task<ValueWebSocketReceiveResult> receiving = socket.ReceiveAsync(buffer.AsMemory(length), _stop.Token).AsTask();
                while (heard && !receiving.IsCompleted)
                {
                    if (await Task.WhenAny(receiving, Task.Delay(Silence, _stop.Token)) == receiving)
                        break;
                    if (Environment.TickCount64 - Interlocked.Read(ref _lastFromGame) < (long)Silence.TotalMilliseconds)
                    {
                        socket.Abort();
                        return true;
                    }
                }
                result = await receiving;
                if (result.MessageType == WebSocketMessageType.Close)
                    return false;
                length += result.Count;
            }
            while (!result.EndOfMessage);
            heard = true;
            if (_game is IPEndPoint game && length > 0)
            {
                try
                {
                    await _udp.SendAsync(buffer.AsMemory(0, length), game, _stop.Token);
                }
                catch (SocketException)
                {
                }
            }
        }
        return false;
    }

    private async Task FromGameAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            UdpReceiveResult datagram;
            try
            {
                datagram = await _udp.ReceiveAsync(_stop.Token);
            }
            catch (SocketException)
            {
                // Windows says so when the game closed the port that an answer went to.
                continue;
            }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            // Only the game on this machine sends here.
            if (!IPAddress.IsLoopback(datagram.RemoteEndPoint.Address))
                continue;
            _game = datagram.RemoteEndPoint;
            Interlocked.Exchange(ref _lastFromGame, Environment.TickCount64);
            if (_socket is not { State: WebSocketState.Open } socket)
                continue;
            try
            {
                await socket.SendAsync(datagram.Buffer, WebSocketMessageType.Binary, endOfMessage: true, _stop.Token);
            }
            catch (Exception exception) when (exception is WebSocketException or IOException or ObjectDisposedException)
            {
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}

/// <summary>
/// The way of a spectator's game to the relay of the lobby: the game asks a port of this client on the
/// loopback address in plain HTTP, the client asks the lobby at its own address, https too, and passes
/// the broadcast on as it comes.
/// </summary>
public sealed class WatchForwarder : IDisposable
{
    private const string TicketHeader = "X-Watch-Ticket";

    private static readonly HttpClient Http = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    private readonly TcpListener _listener;
    private readonly Uri _lobby;
    private readonly CancellationTokenSource _stop = new();

    public WatchForwarder(Uri lobby)
    {
        _lobby = lobby;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(AcceptAsync);
    }

    /// <summary>The port of the loopback address that the game asks for the broadcast.</summary>
    public int Port { get; }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }
            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                NetworkStream stream = client.GetStream();
                string? head = await ReadHeadAsync(stream);
                string[]? requestLine = head?.Split("\r\n")[0].Split(' ');
                if (head is null || requestLine is not { Length: 3 } || requestLine[0] != "GET" || !requestLine[1].StartsWith('/'))
                    return;
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_lobby, requestLine[1]));
                foreach (string line in head.Split("\r\n").Skip(1))
                {
                    int colon = line.IndexOf(':', StringComparison.Ordinal);
                    if (colon > 0 && line[..colon].Trim().Equals(TicketHeader, StringComparison.OrdinalIgnoreCase))
                        request.Headers.TryAddWithoutValidation(TicketHeader, line[(colon + 1)..].Trim());
                }
                using HttpResponseMessage response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, _stop.Token);
                string type = response.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
                // Without a length and with Connection: close the game reads the body until the end.
                byte[] answer = Encoding.ASCII.GetBytes($"HTTP/1.1 {(int)response.StatusCode} {response.ReasonPhrase}\r\nContent-Type: {type}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(answer, _stop.Token);
                await using Stream body = await response.Content.ReadAsStreamAsync(_stop.Token);
                await body.CopyToAsync(stream, 16384, _stop.Token);
            }
            catch (Exception exception) when (exception is IOException or SocketException or HttpRequestException or OperationCanceledException
                or ObjectDisposedException)
            {
            }
        }
    }

    /// <summary>The request line and the headers, up to the empty line, or null for something else.</summary>
    private static async Task<string?> ReadHeadAsync(NetworkStream stream)
    {
        var head = new StringBuilder();
        var one = new byte[1];
        while (head.Length < 16384)
        {
            if (await stream.ReadAsync(one) == 0)
                return null;
            head.Append((char)one[0]);
            if (head.Length >= 4 && head[^1] == '\n' && head[^2] == '\r' && head[^3] == '\n' && head[^4] == '\r')
                return head.ToString(0, head.Length - 4);
        }
        return null;
    }
}
