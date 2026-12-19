using Lobby.Contracts;
using Lobby.Server;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

namespace Lobby.Tests;

/// <summary>
/// The benchmark of the settings plays a recording on the player's client (the site's /benchmark files, SiteTests), never
/// a game on a game server: the hub starts none, and a node keeps no lines of a test game from the lobby.
/// </summary>
public sealed class BenchmarkTests : IClassFixture<LobbyFactory>
{
    private readonly LobbyFactory _factory;

    public BenchmarkTests(LobbyFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task TheLobbyStartsNoBenchmarkOnAGameServer()
    {
        AuthResponse me = await _factory.RegisterAsync("Bencher");
        await using HubConnection hub = await _factory.ConnectAsync(me.Token);
        int launches = _factory.Launcher.Launches.Count;

        // The method of the lobby of before (v160 to the live one of 9 Nov 2026), as an old page would call it.
        await Assert.ThrowsAsync<HubException>(() => hub.InvokeAsync<object>("StartBenchmark", GameIds.Default));

        Assert.Equal(launches, _factory.Launcher.Launches.Count);
        LobbyState state = await hub.InvokeAsync<LobbyState>(LobbyMethods.GetState);
        Assert.Empty(state.Matches);
    }

    [Fact]
    public void ANodeKeepsNoLinesOfATestGameFromTheLobby()
    {
        var dropped = new List<string>();
        string kept = NodeGameConfig.Filter("gameOptions=US=0;M=00maps/destruction station;MC=0;MS=1;SD=1;C=100;SR=0;SC=10000;O=N;S=X:;\n" +
            "testFrames=3990\ntestSpeed=1\ndeterministic=1\nwaitForSpectators=1\nspectator0=ABCDEF0123456789\nspectatorDelaySeconds=0\nsoloPauseSeconds=30\n", null, dropped);
        Assert.Equal(["testFrames", "testSpeed", "deterministic", "waitForSpectators", "spectator0"], dropped);
        Assert.Contains("spectatorDelaySeconds=0\n", kept);
        Assert.Contains("soloPauseSeconds=30\n", kept);
        Assert.DoesNotContain("spectator0=", kept);
    }
}
