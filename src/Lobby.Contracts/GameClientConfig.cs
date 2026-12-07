using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Lobby.Contracts;

/// <summary>The config of the game client for a ticket, which the game reads with -authoritativeClient.</summary>
public static class GameClientConfig
{
    /// <param name="ticket">The ticket from the lobby.</param>
    /// <param name="lobby">The address of the lobby: a spectator watches through its relay.</param>
    /// <param name="cameraHeight">How high the camera may go, in percent of the original game.</param>
    /// <param name="smoothMotion">Whether units move smoothly between the frames of the server, a frame or two later.</param>
    /// <param name="maxFps">The frame limit of the game in the match, 0 for none.</param>
    /// <param name="localPort">With a ticket of the tunnel: the port of the loopback address where the client takes the
    /// UDP of the game to the lobby, or for a spectator where it takes the requests of the game to the relay.</param>
    public static string Build(GameTicket ticket, Uri lobby, int cameraHeight = 100, bool smoothMotion = true, int maxFps = 0, int localPort = 0)
    {
        var text = new StringBuilder();
        bool watch = ticket.Spectator && ticket.RelayPath.Length > 0;
        if (watch && localPort > 0)
            text.AppendLine(CultureInfo.InvariantCulture, $"watch=http://127.0.0.1:{localPort}{ticket.RelayPath}");
        else if (watch)
            text.AppendLine(CultureInfo.InvariantCulture, $"watch=http://{RelayHost(lobby)}:{lobby.Port}{ticket.RelayPath}");
        else if (localPort > 0)
            text.AppendLine(CultureInfo.InvariantCulture, $"server=127.0.0.1:{localPort}");
        else
            text.AppendLine(CultureInfo.InvariantCulture, $"server={HostFor(ticket.Host, lobby)}:{ticket.Port}");
        text.AppendLine("token=" + ticket.Token);
        text.AppendLine(CultureInfo.InvariantCulture, $"slot={ticket.Slot}");
        text.AppendLine("gameOptions=" + ticket.GameOptions);
        if (ticket.Spectator)
            text.AppendLine("spectator=1");
        if (cameraHeight != 100)
            text.AppendLine(CultureInfo.InvariantCulture, $"cameraHeight={cameraHeight}");
        if (!smoothMotion)
            text.AppendLine("smoothMotion=0");
        if (maxFps > 0)
            text.AppendLine(CultureInfo.InvariantCulture, $"maxFps={maxFps}");
        return text.ToString();
    }

    /// <summary>
    /// The address at which a client reaches a game server or the ping port of a region. A lobby that hands
    /// out an address of its home network has its game servers there: a player who came to the lobby from
    /// outside reaches them at the address of the lobby, through the ports that its router forwards.
    /// A name, like that of a server whose address changes, becomes its IPv4 address here: the game takes
    /// addresses only.
    /// </summary>
    public static string HostFor(string host, Uri lobby)
    {
        if (!IPAddress.TryParse(host, out IPAddress? server))
            return Ipv4Of(host)?.ToString() ?? host;
        if (!IsHomeNetwork(server))
            return host;
        IPAddress? lobbyAddress = Ipv4Of(lobby.Host);
        return lobbyAddress is null || IsHomeNetwork(lobbyAddress) ? host : lobbyAddress.ToString();
    }

    /// <summary>Loopback, link-local and the private ranges: addresses that mean nothing outside one network.</summary>
    private static bool IsHomeNetwork(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
            return IPAddress.IsLoopback(address);
        byte[] b = address.GetAddressBytes();
        return b[0] == 10 || b[0] == 127 || (b[0] == 172 && b[1] >= 16 && b[1] < 32) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    private static IPAddress? Ipv4Of(string host)
    {
        if (IPAddress.TryParse(host, out IPAddress? ip))
            return ip.AddressFamily == AddressFamily.InterNetwork ? ip : null;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return IPAddress.Loopback;
        try
        {
            return Dns.GetHostAddresses(host).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
        }
        catch (Exception exception) when (exception is SocketException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The game speaks plain HTTP to IPv4 addresses only.</summary>
    private static string RelayHost(Uri lobby)
    {
        if (lobby.Scheme != Uri.UriSchemeHttp)
            throw new InvalidOperationException("The game watches only through a lobby at an http:// address.");
        return Ipv4Of(lobby.Host)?.ToString() ?? throw new InvalidOperationException($"{lobby.Host} has no IPv4 address, which the game needs.");
    }
}
