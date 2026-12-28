using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Lobby.Contracts;
using Lobby.Server;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Lobby.Tests;

/// <summary>Replays in the layout of the game server's (RecorderClass::startLiveRecording), for the tests.</summary>
public static class TestReplays
{
    public const string HostLogin = "ReplayHost";

    /// <summary>A person in slot 0 (USA, team 0) against an easy bot in slot 1 (China, team 1), on Alpine Assault.</summary>
    public static string Options(string login = HostLogin, string map = "maps/alpine assault") =>
        $"US=0;M=00{map};MC=0;MS=0;SD=7;C=100;SR=0;SC=10000;O=N;S=H{login},0,8088,TT,1,2,0,0,1:CE,3,3,1,1"
        + string.Concat(Enumerable.Repeat(":X", GameOptionsBuilder.MaxSlots - 2)) + ":;";

    /// <param name="end">The end in the header, 0 for a replay of a server stopped before the end of its game.</param>
    /// <param name="slots">The flags of the slots: 40 in the game server's build, 8 in the retail game's.</param>
    /// <param name="orders">The bytes of the orders after the header.</param>
    /// <param name="dataChecksum">The checksum of the INI files of the game that played it.</param>
    public static byte[] Make(string options, uint frames, int end, int slots = 40, int framesPerSecond = 30, int start = 1_766_000_000, int orders = 100,
        uint dataChecksum = 0x5678)
    {
        var bytes = new List<byte>();
        void Int(int value)
        {
            var four = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(four, value);
            bytes.AddRange(four);
        }
        void Wide(string text) => bytes.AddRange(Encoding.Unicode.GetBytes(text + "\0"));
        void Ascii(string text) => bytes.AddRange(Encoding.Latin1.GetBytes(text + "\0"));
        bytes.AddRange("GENREP"u8.ToArray());
        Int(start);
        Int(end);
        Int((int)frames);
        bytes.AddRange(new byte[2 + slots]);
        Wide("Commanders Online");
        bytes.AddRange(new byte[16]);
        Wide("Version 1.04");
        Wide("Dec 20 2026 10:00:00");
        Int(0x10004);
        Int(0x1234);
        Int((int)dataChecksum);
        Ascii(options);
        Ascii("-1");
        Int(1);
        Int(2);
        Int(0);
        Int(framesPerSecond);
        bytes.AddRange(Enumerable.Range(0, orders).Select(i => (byte)(i % 251)));
        return bytes.ToArray();
    }

    /// <summary>The form of a node with a replay and the files beside it.</summary>
    public static MultipartFormDataContent Form(byte[] replay, string? status = null, string? options = null, int logSeconds = 0,
        string? notes = null, string? build = null)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(replay);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, ReplayUpload.FileField, "server.cfg.rep");
        if (status is not null)
            form.Add(new StringContent(status), ReplayUpload.StatusField);
        if (options is not null)
            form.Add(new StringContent(options), ReplayUpload.OptionsField);
        if (logSeconds > 0)
            form.Add(new StringContent(logSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)), ReplayUpload.LogSecondsField);
        if (notes is not null)
            form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(notes)), ReplayUpload.NotesField, ReplayFolder.NotesFile);
        if (build is not null)
            form.Add(new StringContent(build), ReplayUpload.BuildField);
        return form;
    }

    /// <summary>Notes of a replay as the game server writes them beside it (ReplayNotes of the engine).</summary>
    public static string Notes(string build) =>
        $"# notes\nbuild {build}\nsetting logicFramesPerSecond=30\nsetting pathSearch=fast\nsetting deterministic=0\nstop 120 0 7\n";
}

/// <summary>The header of a replay, its length and what the lobby keeps of it, without a lobby.</summary>
public sealed class ReplayHeaderTests
{
    [Fact]
    public void TheHeaderOfACompleteReplayGivesItsTimesFramesRateAndOptions()
    {
        string options = TestReplays.Options();
        ReplayHeader header = ReplayHeader.TryRead(TestReplays.Make(options, frames: 5400, end: 1_766_000_200))!;
        Assert.Equal((1_766_000_000L, 1_766_000_200L, 5400u, 30, options),
            (header.StartTime, header.EndTime, header.Frames, header.FramesPerSecond, header.GameOptions));
        Assert.True(header.Complete);
    }

    [Fact]
    public void TheHeaderGivesTheChecksumOfTheDataThatPlayedIt()
    {
        Assert.Equal("00005678", ReplayHeader.TryRead(TestReplays.Make(TestReplays.Options(), frames: 900, end: 1))!.DataChecksum);
        Assert.Equal("", ReplayHeader.TryRead(TestReplays.Make(TestReplays.Options(), 0, 0).AsSpan(0, 90))!.DataChecksum);
    }

    [Fact]
    public void ThePlaybackOfAReplayTakesTheSettingsOfItsNotesAndNoOthers()
    {
        string lines = NodeGameConfig.ReplayLines("/games/1/replay.rep", TestReplays.Notes("0a1b2c3d"));
        Assert.Equal("playReplay=/games/1/replay.rep\nlogicFramesPerSecond=30\npathSearch=fast\ndeterministic=0\n", lines);
        // A line of the notes that would have the game server write elsewhere, or a value with more than a word, is refused.
        Assert.Throws<InvalidOperationException>(() => NodeGameConfig.ReplayLines("r", "build x\nsetting frameTimes=/tmp/x\n"));
        Assert.Throws<InvalidOperationException>(() => NodeGameConfig.ReplayLines("r", "build x\nsetting pathSearch=fast scenario=x\n"));
        Assert.Equal("0a1b2c3d", ReplayFolder.NotesBuild(TestReplays.Notes("0a1b2c3d")));
        Assert.True(MatchManager.SameBuild("0a1b2c3d", "0A1B2C3"));
        Assert.True(MatchManager.SameBuild("v99", "v99"));
        Assert.False(MatchManager.SameBuild("0a1b2c3d", "0a1b2c4d"));
        Assert.False(MatchManager.SameBuild("0a1b", "0a1b2c3d"));
        Assert.False(MatchManager.SameBuild("", ""));
    }

    [Fact]
    public void AReplayOfAServerStoppedBeforeTheEndIsCut()
    {
        ReplayHeader header = ReplayHeader.TryRead(TestReplays.Make(TestReplays.Options(), frames: 0, end: 0))!;
        Assert.False(header.Complete);
        Assert.Equal(TestReplays.Options(), header.GameOptions);
    }

    [Fact]
    public void TheHeaderOfTheRetailGameWithEightSlotsReadsToo()
    {
        ReplayHeader header = ReplayHeader.TryRead(TestReplays.Make(TestReplays.Options(), frames: 900, end: 5, slots: 8))!;
        Assert.Equal(TestReplays.Options(), header.GameOptions);
        Assert.Equal(30, header.FramesPerSecond);
    }

    [Fact]
    public void AReplayCutInsideItsHeaderKeepsWhatItHas()
    {
        byte[] whole = TestReplays.Make(TestReplays.Options(), frames: 0, end: 0);
        ReplayHeader header = ReplayHeader.TryRead(whole.AsSpan(0, 90))!;
        Assert.Equal((1_766_000_000L, "", 0), (header.StartTime, header.GameOptions, header.FramesPerSecond));
    }

    [Fact]
    public void BytesThatAreNoReplayHaveNoHeader()
    {
        Assert.Null(ReplayHeader.TryRead("PK\u0003\u0004 not a replay at all"u8));
        Assert.Null(ReplayHeader.TryRead("GENREP"u8));
    }

    [Fact]
    public void TheLengthComesFromTheHeaderElseTheStatusElseTheLogElseTheMatch()
    {
        ReplayHeader complete = ReplayHeader.TryRead(TestReplays.Make(TestReplays.Options(), frames: 5400, end: 1))!;
        ReplayHeader cut = ReplayHeader.TryRead(TestReplays.Make(TestReplays.Options(), frames: 0, end: 0))!;
        ReplayHeader bare = new(0, 0, 0, 0, "");
        var none = new ReplayExtras(null, null, 0);
        var status = new GameStatus { LogicFrame = 3000, LogicFramesPerSecond = 30 };
        var started = new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);
        var match = new MatchRecord { StartedAt = started, EndedAt = started.AddSeconds(95) };

        Assert.Equal(180, ReplayRecords.SecondsOf(complete, status, none, match));
        Assert.Equal(100, ReplayRecords.SecondsOf(cut, status, none, match));
        // A status of a server of before its rate is read at the rate of the header.
        Assert.Equal(100, ReplayRecords.SecondsOf(cut, new GameStatus { LogicFrame = 3000 }, none, match));
        Assert.Equal(70, ReplayRecords.SecondsOf(cut, null, new ReplayExtras(null, null, 70), match));
        Assert.Equal(95, ReplayRecords.SecondsOf(bare, null, none, match));
        Assert.Equal(0, ReplayRecords.SecondsOf(bare, null, none, null));
    }

    [Fact]
    public void AGameWithoutAMatchOfTheLobbyTakesItsPlayersFromTheOptionsAndItsResultsFromTheStatus()
    {
        ReplayHeader header = ReplayHeader.TryRead(TestReplays.Make(TestReplays.Options(), frames: 0, end: 0))!;
        Guid account = Guid.NewGuid();
        string status = """{"state":"finished","logicFrame":600,"logicFramesPerSecond":30,"gameOver":true,"slots":[{"slot":0,"defeated":true}],"players":[{"slot":0,"defeated":true},{"slot":1,"victorious":true}]}""";
        ReplayRecord record = ReplayRecords.Build(Guid.NewGuid(), header, new ReplayExtras(status, null, 0), header.GameOptions, null,
            new Dictionary<string, Guid> { ["replayhost"] = account }, _ => null, 1234, DateTime.UtcNow);

        ReplayInfo info = ReplayRecords.ToInfo(record);
        Assert.Equal(20, info.Seconds);
        Assert.Equal("alpine assault", info.MapName);
        Assert.Equal(GameIds.Default, info.Game);
        Assert.Equal(new[]
        {
            new ReplayPlayer(TestReplays.HostLogin, null, Army.Usa, 1, 0, "lost"),
            new ReplayPlayer("", BotDifficulty.Easy, Army.China, 3, 1, "won"),
        }, info.Players);
        Assert.Equal($" {account:N} ", record.Accounts);
        Assert.Equal(new DateTimeOffset(DateTimeOffset.FromUnixTimeSeconds(1_766_000_000).UtcDateTime), info.PlayedAt);
    }

    [Fact]
    public void TheLogTellsHowFarAGameGotAtTheRateItSaidAtItsStart()
    {
        string folder = Path.Combine(Path.GetTempPath(), "lobby-tests", "replay-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string log = Path.Combine(folder, ReplayFolder.LogFile);
            File.WriteAllText(log, "the game logic steps 30 frames a second\n"
                + "logic frame 900, 1 of 1 players connected, 10 objects, 0 sounds and 0 effects recorded\n"
                + "logic frame 1800, 1 of 1 players connected, 12 objects, 0 sounds and 0 effects recorded\n");
            Assert.Equal(60, ReplayFolder.LogSeconds(log));
            Assert.Equal(0, ReplayFolder.LogSeconds(Path.Combine(folder, "none.log")));

            // A folder with an empty replay has none; one with a replay has it, with the options of its config.
            File.WriteAllBytes(Path.Combine(folder, ReplayFolder.ReplayFile), []);
            Assert.Null(ReplayFolder.TryRead(folder));
            File.WriteAllBytes(Path.Combine(folder, ReplayFolder.ReplayFile), TestReplays.Make(TestReplays.Options(), 0, 0));
            File.WriteAllText(Path.Combine(folder, ReplayFolder.ConfigFile), "port=8200\ngameOptions=" + TestReplays.Options() + "\nslot0=abc\n");
            ReplayFiles files = ReplayFolder.TryRead(folder)!;
            Assert.Equal((TestReplays.Options(), 60, (string?)null), (files.Extras.GameOptions, files.Extras.LogSeconds, files.Extras.Status));
            Assert.Null(files.Extras.Build);
            Assert.Null(files.NotesPath);

            // The first line of the log names the build; the notes go with the replay.
            File.WriteAllText(log, "[    0.000] build 8ee1bdb41, revision 4400, commit date 2026-12-21\nthe game logic steps 30 frames a second\n");
            File.WriteAllText(Path.Combine(folder, ReplayFolder.NotesFile), TestReplays.Notes("8ee1bdb41"));
            files = ReplayFolder.TryRead(folder)!;
            Assert.Equal("8ee1bdb41", files.Extras.Build);
            Assert.Equal(Path.Combine(folder, ReplayFolder.NotesFile), files.NotesPath);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AReplayIsSavedUnderTheTimeOfItsGameAndItsMap()
    {
        var record = new ReplayRecord { PlayedAt = new DateTime(2026, 12, 20, 18, 5, 0, DateTimeKind.Utc), MapName = "Tournament: Desert?" };
        Assert.Equal("2026-12-20 18-05 Tournament_ Desert_.rep", ReplayEndpoints.FileNameOf(record));
    }

    [Fact]
    public async Task ANodeDoesNotSendAgainToALobbyOfBeforeTheReplaysButDoesToOneThatDidNotAnswer()
    {
        string folder = Path.Combine(Path.GetTempPath(), "lobby-tests", "replay-answer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllBytes(Path.Combine(folder, ReplayFolder.ReplayFile), TestReplays.Make(TestReplays.Options(), 0, 0));
            ReplayFiles files = ReplayFolder.TryRead(folder)!;
            var lobby = new Uri("http://lobby.test/");
            async Task<ReplayUploader.Outcome> Answer(HttpStatusCode code)
            {
                using var http = new HttpClient(new Answering(code));
                return await ReplayUploader.UploadAsync(http, lobby, "key", Guid.NewGuid(), files, CancellationToken.None);
            }
            Assert.Equal(ReplayUploader.Outcome.Refused, await Answer(HttpStatusCode.NotFound));
            Assert.Equal(ReplayUploader.Outcome.Failed, await Answer(HttpStatusCode.BadGateway));
            Assert.Equal(ReplayUploader.Outcome.Failed, await Answer(HttpStatusCode.TooManyRequests));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private sealed class Answering(HttpStatusCode code) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(code));
    }
}

/// <summary>The replays in a lobby: what the nodes send, the list of the site, its orders and pages, and the download.</summary>
public sealed class ReplayTests : IClassFixture<NodeLobbyFactory>
{
    private readonly NodeLobbyFactory _factory;

    public ReplayTests(NodeLobbyFactory factory)
    {
        _factory = factory;
    }

    private async Task<HttpResponseMessage> SendAsync(Guid matchId, MultipartFormDataContent form, string? key = NodeLobbyFactory.Key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, NodeRoutes.ReplayUrl(matchId)) { Content = form };
        if (key is not null)
            request.Headers.Add(NodeRoutes.KeyHeader, key);
        return await _factory.CreateClient().SendAsync(request);
    }

    private async Task<ReplayPage> ListAsync(string query, string? token = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LobbyRoutes.Replays + query);
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpResponseMessage response = await _factory.CreateClient().SendAsync(request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ReplayPage>())!;
    }

    /// <summary>A match of the lobby as MatchManager keeps one, with the person of the options in slot 0.</summary>
    private async Task<Guid> AddMatchAsync(Guid userId, string login, string mapId, string mapName, string game, DateTime startedAt, int seconds, string result)
    {
        Guid matchId = Guid.NewGuid();
        using IServiceScope scope = _factory.Services.CreateScope();
        LobbyDb db = scope.ServiceProvider.GetRequiredService<LobbyDb>();
        db.Matches.Add(new MatchRecord
        {
            Id = matchId, Name = "A room", MapId = mapId, MapName = mapName, Game = game, Region = "local", State = MatchState.Finished,
            CreatedAt = startedAt.AddSeconds(-20), StartedAt = startedAt, EndedAt = startedAt.AddSeconds(seconds),
            GameOptions = TestReplays.Options(login), Directory = "",
            Players = { new MatchPlayerRecord { Id = Guid.NewGuid(), MatchId = matchId, UserId = userId, Login = login, Slot = 0, Army = Army.Usa, Color = 1, Team = 0, Result = result } },
        });
        await db.SaveChangesAsync();
        return matchId;
    }

    [Fact]
    public async Task OnlyANodeWithAKeyOfTheLobbySendsAReplay()
    {
        byte[] replay = TestReplays.Make(TestReplays.Options(), 900, 1);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(Guid.NewGuid(), TestReplays.Form(replay), key: null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(Guid.NewGuid(), TestReplays.Form(replay), key: "a wrong key")).StatusCode);
        // Bytes that are no replay, and an empty one, are refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(Guid.NewGuid(), TestReplays.Form("not a replay"u8.ToArray()))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(Guid.NewGuid(), TestReplays.Form([]))).StatusCode);
    }

    [Fact]
    public async Task AReplayOfAMatchOfTheLobbyIsListedWithItsMatchAndDownloads()
    {
        AuthResponse host = await _factory.RegisterAsync("ReplayOwn");
        DateTime started = new(2026, 12, 19, 21, 30, 0, DateTimeKind.Utc);
        Guid matchId = await AddMatchAsync(host.User.Id, host.User.Login, "alpine-assault", "Alpine Assault", GameIds.ZeroHour, started, 400, "won");
        // The game server was stopped before the end: the replay is cut, the status tells its length and the bot's result.
        byte[] cut = TestReplays.Make(TestReplays.Options(host.User.Login), 0, 0);
        string status = """{"state":"finished","logicFrame":9000,"logicFramesPerSecond":30,"gameOver":true,"slots":[{"slot":0,"victorious":true}],"players":[{"slot":0,"victorious":true},{"slot":1,"defeated":true}]}""";
        HttpResponseMessage sent = await SendAsync(matchId, TestReplays.Form(cut, status));
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        Assert.True((await sent.Content.ReadFromJsonAsync<ReplayReceipt>())!.Stored);

        ReplayInfo info = (await ListAsync("?limit=100")).Replays.Single(r => r.MatchId == matchId);
        Assert.Equal((300, "alpine-assault", "Alpine Assault", GameIds.ZeroHour, false, (long)cut.Length),
            (info.Seconds, info.MapId, info.MapName, info.Game, info.Complete, info.Size));
        Assert.Equal(new DateTimeOffset(started), info.PlayedAt);
        Assert.Equal(new[]
        {
            new ReplayPlayer(host.User.Login, null, Army.Usa, 1, 0, "won"),
            new ReplayPlayer("", BotDifficulty.Easy, Army.China, 3, 1, "lost"),
        }, info.Players);

        // Anyone downloads it, as a file to save.
        HttpResponseMessage download = await _factory.CreateClient().GetAsync(LobbyRoutes.ReplayFileUrl(matchId));
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(cut, await download.Content.ReadAsByteArrayAsync());
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("2026-12-19 21-30 Alpine Assault.rep", download.Content.Headers.ContentDisposition?.FileNameStar ?? download.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.Equal(HttpStatusCode.NotFound, (await _factory.CreateClient().GetAsync(LobbyRoutes.ReplayFileUrl(Guid.NewGuid()))).StatusCode);

        // The same cut replay again changes nothing; the complete one takes its place; a cut one after it does not.
        Assert.False((await (await SendAsync(matchId, TestReplays.Form(cut, status))).Content.ReadFromJsonAsync<ReplayReceipt>())!.Stored);
        byte[] complete = TestReplays.Make(TestReplays.Options(host.User.Login), 9030, 1_766_000_400);
        Assert.True((await (await SendAsync(matchId, TestReplays.Form(complete, status))).Content.ReadFromJsonAsync<ReplayReceipt>())!.Stored);
        byte[] longerCut = TestReplays.Make(TestReplays.Options(host.User.Login), 0, 0, orders: 5000);
        Assert.False((await (await SendAsync(matchId, TestReplays.Form(longerCut, status))).Content.ReadFromJsonAsync<ReplayReceipt>())!.Stored);
        info = (await ListAsync("?limit=100")).Replays.Single(r => r.MatchId == matchId);
        Assert.Equal((301, true, (long)complete.Length), (info.Seconds, info.Complete, info.Size));
        Assert.Equal(complete, await _factory.CreateClient().GetByteArrayAsync(LobbyRoutes.ReplayFileUrl(matchId)));
        Assert.Empty(Directory.EnumerateFiles(_factory.ReplaysDirectory, "*.part"));
    }

    [Fact]
    public async Task AReplayKeepsTheBuildAndTheNotesThatItsPlaybackNeedsWhichOnlyANodeGets()
    {
        Guid matchId = Guid.NewGuid();
        byte[] replay = TestReplays.Make(TestReplays.Options(), 900, 1);
        string notes = TestReplays.Notes("0a1b2c3d");
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(matchId, TestReplays.Form(replay, notes: notes, build: "0A1B2C3D"))).StatusCode);
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            ReplayRecord record = await scope.ServiceProvider.GetRequiredService<LobbyDb>().Replays.SingleAsync(r => r.MatchId == matchId);
            Assert.Equal(("0a1b2c3d", "00005678"), (record.Build, record.DataChecksum));
        }
        // No game server of that build runs: the replay downloads, and nobody watches it.
        Assert.False((await ListAsync("?limit=100")).Replays.Single(r => r.MatchId == matchId).CanWatch);

        async Task<HttpResponseMessage> GetAsync(string path, string? key)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            if (key is not null)
                request.Headers.Add(NodeRoutes.KeyHeader, key);
            return await _factory.CreateClient().SendAsync(request);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(NodeRoutes.ReplayNotesUrl(matchId), null)).StatusCode);
        Assert.Equal(notes, await (await GetAsync(NodeRoutes.ReplayNotesUrl(matchId), NodeLobbyFactory.Key)).Content.ReadAsStringAsync());
        Assert.Equal(replay, await (await GetAsync(NodeRoutes.ReplayUrl(matchId), NodeLobbyFactory.Key)).Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(NodeRoutes.ReplayNotesUrl(Guid.NewGuid()), NodeLobbyFactory.Key)).StatusCode);

        // A complete replay without notes takes the place of a cut one with them, and the notes, which were of the other, go.
        Guid cut = Guid.NewGuid();
        await SendAsync(cut, TestReplays.Form(TestReplays.Make(TestReplays.Options(), 0, 0), notes: notes));
        await SendAsync(cut, TestReplays.Form(TestReplays.Make(TestReplays.Options(), 900, 1)));
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(NodeRoutes.ReplayNotesUrl(cut), NodeLobbyFactory.Key)).StatusCode);
    }

    [Fact]
    public async Task TheNodesKeepTheBuildsOfTheReplaysOfTheWindowOfWatch()
    {
        // A lobby of its own, whose window the test changes.
        using var factory = new NodeLobbyFactory();
        var tests = new ReplayTests(factory);
        int daysAgo(int days) => (int)DateTimeOffset.UtcNow.AddDays(-days).ToUnixTimeSeconds();
        await tests.SendAsync(Guid.NewGuid(), TestReplays.Form(TestReplays.Make(TestReplays.Options(), 900, 1, start: daysAgo(2)), notes: TestReplays.Notes("2222222b")));
        await tests.SendAsync(Guid.NewGuid(), TestReplays.Form(TestReplays.Make(TestReplays.Options(), 900, 1, start: daysAgo(40)), notes: TestReplays.Notes("1111111a")));
        // A replay without notes plays nowhere: its build needs no release.
        await tests.SendAsync(Guid.NewGuid(), TestReplays.Form(TestReplays.Make(TestReplays.Options(), 900, 1, start: daysAgo(1)), build: "3333333c"));

        async Task<string> BuildsAsync(string? key = NodeLobbyFactory.Key)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, NodeRoutes.ReplayBuilds);
            if (key is not null)
                request.Headers.Add(NodeRoutes.KeyHeader, key);
            HttpResponseMessage response = await factory.CreateClient().SendAsync(request);
            return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync() : response.StatusCode.ToString();
        }
        Assert.Equal("Unauthorized", await BuildsAsync(null));
        // By default every kept replay with notes.
        Assert.Equal("1111111a\n2222222b\n", await BuildsAsync());
        // A window of 30 days: the builds of the replays of the last 30 days only.
        factory.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<LobbyOptions>>().Value.Replays.WatchDays = 30;
        Assert.Equal("2222222b\n", await BuildsAsync());
    }

    [Fact]
    public async Task TheListSortsByDateLengthMapAndPlayersInPagesAndShowsAPlayerHisOwn()
    {
        // A lobby of its own: the list holds these replays alone.
        using var factory = new NodeLobbyFactory();
        var tests = new ReplayTests(factory);
        AuthResponse mine = await factory.RegisterAsync("ReplayMine");
        AuthResponse other = await factory.RegisterAsync("ReplayOther");
        var day = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        Guid a = await tests.AddMatchAsync(mine.User.Id, mine.User.Login, "alpine-assault", "Alpine Assault", GameIds.Default, day, 600, "won");
        Guid b = await tests.AddMatchAsync(other.User.Id, other.User.Login, "x", "Barren Badlands", GameIds.Default, day.AddDays(1), 1200, "lost");
        Guid c = await tests.AddMatchAsync(other.User.Id, other.User.Login, "y", "casino", GameIds.Default, day.AddDays(2), 60, "won");
        foreach (Guid id in new[] { a, b, c })
            Assert.Equal(HttpStatusCode.OK, (await tests.SendAsync(id, TestReplays.Form(TestReplays.Make(TestReplays.Options(), 0, 0)))).StatusCode);
        // A game the lobby has no match of: its people by their logins, three players with a second bot.
        Guid d = Guid.NewGuid();
        string options = $"US=0;M=00maps/unknown place;MC=0;MS=0;SD=7;C=100;S=H{mine.User.Login},0,8088,TT,1,2,0,0,1:CE,3,3,1,1:CH,4,4,2,1:X;";
        Assert.Equal(HttpStatusCode.OK, (await tests.SendAsync(d, TestReplays.Form(TestReplays.Make(options, 30 * 30, 1, start: (int)new DateTimeOffset(day.AddDays(3)).ToUnixTimeSeconds())))).StatusCode);

        async Task<Guid[]> Order(string query, string? token = null) => (await tests.ListAsync(query, token)).Replays.Select(r => r.MatchId).ToArray();
        Assert.Equal(new[] { d, c, b, a }, await Order(""));
        Assert.Equal(new[] { a, b, c, d }, await Order("?sort=date&order=asc"));
        Assert.Equal(new[] { b, a, c, d }, await Order("?sort=length"));
        Assert.Equal(new[] { d, c, a, b }, await Order("?sort=length&order=asc"));
        Assert.Equal(new[] { a, b, c, d }, await Order("?sort=map"));
        Assert.Equal(new[] { d, c, b, a }, await Order("?sort=map&order=desc"));
        Assert.Equal(new[] { d, c, b, a }, await Order("?sort=players"));
        Assert.Equal(new[] { c, b, a, d }, await Order("?sort=players&order=asc"));
        Assert.Equal(new[] { d, c, b, a }, await Order("?sort=nonsense"));

        ReplayPage page = await tests.ListAsync("?offset=1&limit=2");
        Assert.Equal(4, page.Total);
        Assert.Equal(new[] { c, b }, page.Replays.Select(r => r.MatchId));
        Assert.Equal(3, (await tests.ListAsync("")).Replays.Single(r => r.MatchId == d).Players.Count);

        // Only mine: the player's games, of a match or by his login; not without a sign-in.
        Assert.Equal(new[] { d, a }, await Order("?mine=true", mine.Token));
        Assert.Equal(new[] { c, b }, await Order("?mine=true", other.Token));
        HttpResponseMessage anonymous = await factory.CreateClient().GetAsync(LobbyRoutes.Replays + "?mine=true");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task AReplayOfHiddenLoginsAloneIsNeitherKeptNorListed()
    {
        using var factory = new NodeLobbyFactory();
        var tests = new ReplayTests(factory);
        var day = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        int start = (int)new DateTimeOffset(day).ToUnixTimeSeconds();
        static string Two(string first, string second) =>
            $"US=0;M=00maps/alpine assault;MC=0;MS=0;SD=7;C=100;S=H{first},0,8088,TT,1,2,0,0,1:H{second},0,8088,TT,2,3,1,1,1:X;";
        // Kept before the logins were hidden: no longer listed once they are.
        Guid before = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.OK, (await tests.SendAsync(before, TestReplays.Form(TestReplays.Make(TestReplays.Options("Probe12"), 900, 1, start: start)))).StatusCode);
        Assert.Single((await tests.ListAsync("")).Replays);

        factory.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<LobbyOptions>>().Value.Replays.HiddenLogins = "probe[0-9]+|tester";
        Assert.Empty((await tests.ListAsync("")).Replays);
        Assert.Equal(0, (await tests.ListAsync("")).Total);

        // Hidden people alone, against a bot: not kept.
        Guid hidden = Guid.NewGuid();
        HttpResponseMessage response = await tests.SendAsync(hidden, TestReplays.Form(TestReplays.Make(Two("PROBE77", "Tester"), 900, 1, start: start)));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False((await response.Content.ReadFromJsonAsync<ReplayReceipt>())!.Stored);
        // A person the pattern does not match as a whole is kept: with a hidden one, or whose login only starts like one.
        Guid mixed = Guid.NewGuid();
        Assert.True((await (await tests.SendAsync(mixed, TestReplays.Form(TestReplays.Make(Two("Probe1", "Someone"), 900, 1, start: start + 60))))
            .Content.ReadFromJsonAsync<ReplayReceipt>())!.Stored);
        Guid longer = Guid.NewGuid();
        Assert.True((await (await tests.SendAsync(longer, TestReplays.Form(TestReplays.Make(TestReplays.Options("Probe1x"), 900, 1, start: start + 120))))
            .Content.ReadFromJsonAsync<ReplayReceipt>())!.Stored);
        Assert.Equal(new[] { longer, mixed }, (await tests.ListAsync("")).Replays.Select(r => r.MatchId));

        ReplayStore store = factory.Services.GetRequiredService<ReplayStore>();
        Assert.False(store.IsHidden([new ReplayPlayer("Probe1", BotDifficulty.Easy, Army.Usa, 0, 0, "")]));
        // A pattern that is no regular expression hides nothing.
        factory.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<LobbyOptions>>().Value.Replays.HiddenLogins = "probe[";
        Assert.False(store.IsHidden([new ReplayPlayer("Probe1", null, Army.Usa, 0, 0, "")]));
        Assert.Equal(3, (await tests.ListAsync("")).Total);
    }

    [Fact]
    public void TheKeysGoCoarseFirstAndEachOnce()
    {
        string[] names = Enumerable.Range(0, 77).Select(i => $"{i * 900:D10}-{i:D10}.key").ToArray();
        string[] order = ReplayKeys.CoarseFirst(names).ToArray();
        Assert.Equal([names[0], names[32], names[64], names[16], names[48], names[8]], order.Take(6));
        Assert.Equal(names, order.Order(StringComparer.Ordinal));
        Assert.Empty(ReplayKeys.CoarseFirst([]));
        Assert.True(ReplayKeys.IsName("0000000900-0000000120.key"));
        foreach (string odd in new[] { "", "900-120.key", "0000000900-0000000120.key.part", "../00000900-0000000120.key", "0000000900-0000000120.key\n" })
            Assert.False(ReplayKeys.IsName(odd), odd);
    }

    // The keys of a replay (ReplayKeys): only for a replay that the lobby keeps, only from a node and only for one.
    [Fact]
    public async Task TheKeysOfAReplayStayBesideItForTheNodesAlone()
    {
        const string Name = "0000000900-0000000120.key";
        async Task<HttpResponseMessage> KeyAsync(HttpMethod method, string path, byte[]? body = null, bool key = true)
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null)
                request.Content = new PacedContent(body, 1 << 20);
            if (key)
                request.Headers.Add(NodeRoutes.KeyHeader, NodeLobbyFactory.Key);
            return await _factory.CreateClient().SendAsync(request);
        }
        async Task<string> NamesAsync(Guid id) =>
            string.Join(' ', (await (await KeyAsync(HttpMethod.Get, NodeRoutes.ReplayKeysUrl(id))).Content.ReadFromJsonAsync<string[]>())!);
        Guid matchId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Gone, (await KeyAsync(HttpMethod.Get, NodeRoutes.ReplayKeysUrl(matchId))).StatusCode);
        Assert.Equal(HttpStatusCode.Gone, (await KeyAsync(HttpMethod.Post, NodeRoutes.ReplayKeyUrl(matchId, Name), [1])).StatusCode);
        await SendAsync(matchId, TestReplays.Form(TestReplays.Make(TestReplays.Options(), 900, 1), notes: TestReplays.Notes("0a1b2c3d")));
        Assert.Equal("", await NamesAsync(matchId));

        byte[] bytes = Enumerable.Range(0, 100_000).Select(i => (byte)(i % 253)).ToArray();
        Assert.Equal(HttpStatusCode.Unauthorized, (await KeyAsync(HttpMethod.Post, NodeRoutes.ReplayKeyUrl(matchId, Name), bytes, key: false)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await KeyAsync(HttpMethod.Post, NodeRoutes.ReplayKeyUrl(matchId, Name), bytes)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await KeyAsync(HttpMethod.Post, NodeRoutes.ReplayKeyUrl(matchId, "odd.key"), bytes)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await KeyAsync(HttpMethod.Post, NodeRoutes.ReplayKeyUrl(matchId, "0000001800-0000000120.key"), [])).StatusCode);
        Assert.Equal(Name, await NamesAsync(matchId));
        Assert.Equal(bytes, await (await KeyAsync(HttpMethod.Get, NodeRoutes.ReplayKeyUrl(matchId, Name))).Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await KeyAsync(HttpMethod.Get, NodeRoutes.ReplayKeyUrl(matchId, "0000001800-0000000120.key"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await KeyAsync(HttpMethod.Get, NodeRoutes.ReplayKeyUrl(matchId, Name), key: false)).StatusCode);
    }

    [Fact]
    public async Task TheCommandSendsTheReplaysOfTheFoldersOfANodeAndLeavesOutThoseWithoutOne()
    {
        string root = Path.Combine(Path.GetTempPath(), "lobby-tests", "replay-command-" + Guid.NewGuid().ToString("N"));
        string games = Path.Combine(root, "node-games-blue");
        try
        {
            Guid done = Guid.NewGuid();
            Guid empty = Guid.NewGuid();
            Guid none = Guid.NewGuid();
            Guid running = Guid.NewGuid();
            foreach (Guid id in new[] { done, empty, none, running })
                Directory.CreateDirectory(Path.Combine(games, id.ToString("N")));
            Directory.CreateDirectory(Path.Combine(games, "not-a-game"));
            File.WriteAllBytes(Path.Combine(games, done.ToString("N"), ReplayFolder.ReplayFile), TestReplays.Make(TestReplays.Options(), 0, 0));
            File.WriteAllText(Path.Combine(games, done.ToString("N"), ReplayFolder.StatusFile), """{"state":"finished","logicFrame":1500,"logicFramesPerSecond":30,"gameOver":true}""");
            File.WriteAllBytes(Path.Combine(games, empty.ToString("N"), ReplayFolder.ReplayFile), []);
            File.WriteAllBytes(Path.Combine(games, running.ToString("N"), ReplayFolder.ReplayFile), TestReplays.Make(TestReplays.Options(), 0, 0));
            File.WriteAllText(Path.Combine(games, running.ToString("N"), ReplayFolder.StatusFile), """{"state":"running","logicFrame":300,"gameOver":false}""");
            string keys = Path.Combine(games, done.ToString("N"), ReplayFolder.KeysFolder);
            Directory.CreateDirectory(keys);
            File.WriteAllBytes(Path.Combine(keys, "0000000900-0000000120.key"), [1, 2, 3]);
            string keyFile = Path.Combine(root, "node-key");
            File.WriteAllText(keyFile, NodeLobbyFactory.Key + "\n");

            var output = new StringWriter();
            int code = await ReplayUploader.RunAsync(
                [ReplayUploader.Switch, "--lobby", _factory.Server.BaseAddress.ToString(), "--key-file", keyFile, games], output, _factory.CreateClient());
            Assert.Equal(0, code);
            Assert.Contains("1 still running, 1 stored, 2 without a replay", output.ToString());
            Assert.Contains("1 keys stored", output.ToString());
            Assert.Single(_factory.Services.GetRequiredService<ReplayStore>().KeysOf(done)!);
            ReplayInfo info = (await ListAsync("?limit=100")).Replays.Single(r => r.MatchId == done);
            Assert.Equal(50, info.Seconds);
            Assert.DoesNotContain((await ListAsync("?limit=100")).Replays, r => r.MatchId == running);

            // Again: the lobby has it already.
            output = new StringWriter();
            Assert.Equal(0, await ReplayUploader.RunAsync(
                ["--lobby", _factory.Server.BaseAddress.ToString(), "--key-file", keyFile, Path.Combine(games, done.ToString("N"))], output, _factory.CreateClient()));
            Assert.Contains("1 kept", output.ToString());
            // Without a key it says how it is used.
            Assert.Equal(2, await ReplayUploader.RunAsync(["--lobby", _factory.Server.BaseAddress.ToString(), games], new StringWriter(), _factory.CreateClient()));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
