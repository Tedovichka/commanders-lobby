using System.Net;
using System.Net.Sockets;

namespace Lobby.Server;

/// <summary>The address of the client of a request, also behind the tunnel of Cloudflare.</summary>
public static class ClientAddress
{
    /// <summary>
    /// cloudflared on this machine brings every request from the loopback address, with the address of the
    /// client in CF-Connecting-IP; that header counts only then, since anybody else could send it. An IPv6
    /// client counts by its /64 network (Group), which one machine usually has whole.
    /// </summary>
    public static string Of(HttpContext context)
    {
        IPAddress? remote = context.Connection.RemoteIpAddress;
        if (remote is not null && IPAddress.IsLoopback(remote)
            && context.Request.Headers["CF-Connecting-IP"].ToString() is { Length: > 0 } forwarded && IPAddress.TryParse(forwarded, out IPAddress? client))
            return Group(client);
        return remote is null ? "unknown" : Group(remote);
    }

    /// <summary>An IPv4 address as it is, also one written as IPv6; an IPv6 address as its /64 network.</summary>
    public static string Group(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return address.ToString();
        byte[] bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }
}
