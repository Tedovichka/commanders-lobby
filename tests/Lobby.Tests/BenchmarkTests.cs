using System.IO.Compression;
using Lobby.Contracts;
using Lobby.Server;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging.Abstractions;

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
    public void AGameHasTheRecordingOfItsOwnData()
    {
        string site = Directory.CreateTempSubdirectory("lobby-benchmark").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(site, "benchmark"));
            void Recording(string file, string header)
            {
                using var gzip = new GZipStream(File.Create(Path.Combine(site, "benchmark", file)), CompressionLevel.Fastest);
                gzip.Write(System.Text.Encoding.Latin1.GetBytes("# a recording\n" + header + "\n#broadcast\n#game=no line of the header\n\0\u00FF"));
            }
            Recording("bench-gfx-p17-v2.bin.gz", "benchmark=bench-gfx-p17-v2\ndataChecksum=b649b667\ngameOptions=US=0;M=00maps/destruction station;MC=0;S=X:;");
            Recording("bench-contra-p16-v2.bin.gz", "#game=contra\n#map=Destruction Station\ndataChecksum=1C6C4580");
            Recording("bench-contra-p17-v2.bin.gz", "#game=contra\n#map=Destruction Station\ndataChecksum=1C6C4580");
            Recording("bench-tedovichka-patch-p17-v2.bin.gz", "#game=tedovichka-patch\n#map=[ZH] Whiteout\ndataChecksum=0BADF00D");
            Recording("battle-8x500-p17.bin.gz", "dataChecksum=FEAAE3F3");
            File.WriteAllText(Path.Combine(site, "benchmark", "bench-torn-p17-v2.bin.gz"), "not gzip");
            IReadOnlyList<BenchmarkRecording> recordings = BenchmarkFiles.Read(site, NullLogger.Instance);
            Assert.Equal(4, recordings.Count);
            BenchmarkInfo? Of(string id, string checksum) => BenchmarkFiles.For(new GameEntry { Id = id, DataChecksum = checksum }, recordings);

            Assert.Equal(new BenchmarkInfo("bench-gfx", "Destruction Station"), Of(GameIds.Default, "B649B667"));
            // A mod with the data of the patch, pictures alone, plays the patch's; one with its own data its own.
            Assert.Equal(new BenchmarkInfo("bench-gfx", "Destruction Station"), Of("zh-remastered", "B649B667"));
            Assert.Equal(new BenchmarkInfo("bench-contra", "Destruction Station"), Of("contra", "1C6C4580"));
            // A game whose checksum the lobby does not know goes by its id.
            Assert.Equal(new BenchmarkInfo("bench-tedovichka-patch", "[ZH] Whiteout"), Of("tedovichka-patch", ""));
            // Other data than those recorded, which an engine would refuse, or no recording that the settings play.
            Assert.Null(Of("contra", "11111111"));
            Assert.Null(Of("zh104", "FEAAE3F3"));
            Assert.Null(Of("ww2", ""));
            Assert.Empty(BenchmarkFiles.Read("", NullLogger.Instance));
            Assert.Empty(BenchmarkFiles.Read(Path.Combine(site, "none"), NullLogger.Instance));
        }
        finally
        {
            Directory.Delete(site, true);
        }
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
