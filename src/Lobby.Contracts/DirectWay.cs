using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Lobby.Contracts;

/// <summary>
/// The direct way of the game traffic to a lobby: its own TLS port at its own address, past the proxy or
/// the tunnel of Cloudflare, which carried a single WebSocket at about 1.2 MB a second and held the rest
/// back for seconds. The lobby makes its certificate itself; the clients and the nodes know it by the
/// hash that the lobby gives them over its usual address, and take no other.
/// </summary>
public static class DirectWay
{
    /// <summary>
    /// The buffers of the UDP sockets of the tunnels: a battle of thousands of units sends more than a
    /// megabyte a second, and the 64 KB of Windows or the 208 KB of Linux let the datagrams of a slow frame of
    /// the game go. Linux gives no more than its net.core.rmem_max.
    /// </summary>
    public const int UdpBufferBytes = 4 * 1024 * 1024;

    /// <summary>A UDP socket of a tunnel on the loopback address, with the buffers of UdpBufferBytes.</summary>
    public static System.Net.Sockets.UdpClient LoopbackUdp()
    {
        var udp = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        udp.Client.ReceiveBufferSize = UdpBufferBytes;
        udp.Client.SendBufferSize = UdpBufferBytes;
        return udp;
    }

    /// <summary>How long the direct way may take to open before the usual one is taken.</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(4);

    /// <summary>The hash of a certificate as the lobby gives it: SHA-256 of its DER bytes in hex.</summary>
    public static string Hash(X509Certificate certificate) => Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));

    /// <summary>A check of the server's certificate that takes only the one with this hash, whatever the name and the issuer.</summary>
    public static RemoteCertificateValidationCallback Pin(string hash) =>
        (_, certificate, _, _) => certificate is not null && string.Equals(Hash(certificate), hash, StringComparison.OrdinalIgnoreCase);

    /// <summary>The address of a WebSocket of the lobby on its direct way: the direct address with the path and query of the usual one.</summary>
    public static Uri Url(string directUrl, Uri usual) => new(new Uri(directUrl.TrimEnd('/') + "/"), usual.PathAndQuery.TrimStart('/'));
}
