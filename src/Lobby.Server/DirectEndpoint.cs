using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Lobby.Contracts;

namespace Lobby.Server;

/// <summary>
/// The direct way of the game traffic: a TLS port at the address of this machine for the tunnels of the
/// players and of the nodes only, past the proxy or the tunnel of Cloudflare in front of the lobby. Through
/// Cloudflare a WebSocket across the Atlantic carried about 1.2 MB a second and held the rest back for
/// seconds, while a battle of thousands of units sends more. The certificate is the lobby's own, made once;
/// the clients and the nodes take it by its hash, which they have from the lobby (DirectWay).
/// </summary>
public sealed class DirectEndpoint
{
    private DirectEndpoint(int port, string url, X509Certificate2? certificate)
    {
        Port = port;
        Url = url;
        Certificate = certificate;
        Hash = certificate is null ? "" : DirectWay.Hash(certificate);
    }

    /// <summary>The port, 0 when there is no direct way.</summary>
    public int Port { get; }

    /// <summary>wss://address:port, or empty.</summary>
    public string Url { get; }

    public X509Certificate2? Certificate { get; }

    /// <summary>The hash of the certificate for the clients and the nodes, or empty.</summary>
    public string Hash { get; }

    public static readonly DirectEndpoint None = new(0, "", null);

    /// <summary>The direct way of the options, with the certificate of its file, made when there is none yet.</summary>
    public static DirectEndpoint Create(DirectOptions options, string dataDirectory, ILogger log)
    {
        if (options.Port <= 0 || options.PublicHost.Trim().Length == 0)
            return None;
        string file = Path.IsPathRooted(options.CertificateFile) ? options.CertificateFile : Path.Combine(dataDirectory, options.CertificateFile);
        X509Certificate2 certificate = LoadOrMake(file);
        string host = options.PublicHost.Trim();
        int publicPort = options.PublicPort > 0 ? options.PublicPort : options.Port;
        string url = $"wss://{(IPAddress.TryParse(host, out IPAddress? ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "[" + host + "]" : host)}:{publicPort}";
        var direct = new DirectEndpoint(options.Port, url, certificate);
        log.LogInformation("Tunnels of the games also at {Url} on port {Port}, certificate {Hash}", url, options.Port, direct.Hash);
        return direct;
    }

    private static X509Certificate2 LoadOrMake(string file)
    {
        if (File.Exists(file))
            return X509CertificateLoader.LoadPkcs12FromFile(file, null);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Commanders Online lobby", key, HashAlgorithmName.SHA256);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 made = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(20));
        byte[] pfx = made.Export(X509ContentType.Pfx);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write))
        {
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            stream.Write(pfx);
        }
        return X509CertificateLoader.LoadPkcs12(pfx, null);
    }

    /// <summary>Listens to an http URL of the configuration, as Kestrel does with the urls when the code listens to nothing.</summary>
    public static void Listen(Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions kestrel, string url)
    {
        BindingAddress address = BindingAddress.Parse(url);
        if (address.Scheme != "http")
            throw new InvalidOperationException($"The lobby listens to http URLs only, besides its direct way: {url}");
        if (address.Host is "localhost")
            kestrel.ListenLocalhost(address.Port);
        else if (address.Host is "*" or "+" or "0.0.0.0" or "[::]")
            kestrel.ListenAnyIP(address.Port);
        else
            kestrel.Listen(IPAddress.Parse(address.Host.Trim('[', ']')), address.Port);
    }

    /// <summary>Whether a request came over the direct port.</summary>
    public bool Carried(HttpContext context) => Port > 0 && context.Connection.LocalPort == Port;

    /// <summary>The direct port serves the tunnels and nothing else: the rest of the lobby stays behind its proxy.</summary>
    public static bool Serves(PathString path) =>
        path.StartsWithSegments("/play") || path.StartsWithSegments("/node/tunnel");
}
