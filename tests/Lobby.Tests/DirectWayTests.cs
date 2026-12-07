using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Lobby.Contracts;

namespace Lobby.Tests;

/// <summary>The direct way of the game traffic past the proxy of the lobby: its addresses and its certificate.</summary>
public sealed class DirectWayTests
{
    [Fact]
    public void ATunnelKeepsItsPathAndQueryOnTheDirectWay()
    {
        var usual = new Uri("wss://play.example.net/play/0123456789abcdef0123456789abcdef?token=AB%2BCD");
        Uri direct = DirectWay.Url("wss://203.0.113.7:443", usual);
        Assert.Equal("wss://203.0.113.7/play/0123456789abcdef0123456789abcdef?token=AB%2BCD", direct.AbsoluteUri);
        Assert.Equal(443, direct.Port);
        Assert.Equal("wss://203.0.113.7:8443/node/tunnel/42", DirectWay.Url("wss://203.0.113.7:8443/", new Uri("wss://lobby/node/tunnel/42")).AbsoluteUri);
    }

    [Fact]
    public void TheDirectWayTakesOnlyTheCertificateOfItsHash()
    {
        using X509Certificate2 lobby = SelfSigned("CN=Commanders Online lobby");
        using X509Certificate2 stranger = SelfSigned("CN=Commanders Online lobby");
        var pin = DirectWay.Pin(DirectWay.Hash(lobby));
        Assert.True(pin(this, lobby, null, System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.False(pin(this, stranger, null, System.Net.Security.SslPolicyErrors.None));
        Assert.False(pin(this, null, null, System.Net.Security.SslPolicyErrors.RemoteCertificateNotAvailable));
    }

    private static X509Certificate2 SelfSigned(string name)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return new CertificateRequest(name, key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }
}
